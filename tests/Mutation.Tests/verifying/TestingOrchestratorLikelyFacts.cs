using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>検出しそうなテストを先に試す隔離実行の境界の検査</summary>
public sealed class TestingOrchestratorLikelyFacts
{
    /// <summary>変異のない対照の run を指す連番</summary>
    private const int ControlId = -1;

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>三件のテストの名簿</summary>
    private static readonly TestRoster Roster = new(["W.A", "W.B", "W.C"], [10, 10, 10]);

    /// <summary>
    /// 先に試したテストの検出を変異のない同じ列の成功で裏付けて全名簿なしに確定し同じ列の対照を変異の間で一度だけ走らせること
    /// メモリが足りれば先に起動した次の worker を対照のために捨てないこと
    /// </summary>
    [Test]
    public async Task A_detection_by_the_likely_tests_settles_without_the_whole_roster()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.SubsetAnswer(1, "W.C,W.A", Killed("W.A")),
            ScriptedWorkerRun.SubsetAnswer(2, "W.C,W.A", Killed("W.C")),
            ScriptedWorkerRun.SubsetAnswer(ControlId, "W.C,W.A", Survived())
        );

        var execution = await run.ExecuteAsync(Roster, Plan(1, 2, 0), Plan(2, 2, 0));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.A"));
        await Assert.That(execution.Verdict(2)).IsEqualTo(new MutantVerdict.Killed("W.C"));
        await Assert.That(Runs(execution)).IsEqualTo("1:W.C,W.A -1:W.C,W.A 2:W.C,W.A");
        await Assert
            .That(execution.Calls.Count(call => call.Request == WorkerCall.InitRequest))
            .IsEqualTo(3);
    }

    /// <summary>変異のない同じ列が失敗すれば先に試したテストの失敗を検出とせず全名簿の結果で決めること</summary>
    [Test]
    public async Task A_failure_that_the_unmutated_tests_share_is_decided_by_the_whole_roster()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.SubsetAnswer(1, "W.C", Killed("W.C")),
            ScriptedWorkerRun.SubsetAnswer(ControlId, "W.C", Killed("W.C")),
            ScriptedWorkerRun.IsolatedAnswer(1, Survived())
        );

        var execution = await run.ExecuteAsync(Roster, Plan(1, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(Runs(execution)).IsEqualTo("1:W.C -1:W.C 1:W.A,W.B,W.C");
    }

    /// <summary>先に試したテストが全て成功しても生存とせず全名簿を別の新規 process で走らせて走らせたテストの数と時間に両方を数えること</summary>
    [Test]
    public async Task Passing_likely_tests_leave_the_verdict_to_the_whole_roster()
    {
        using var run = ScriptedWorkerRun.WithScriptedTiming(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.Nth(ScriptedWorkerRun.IsolatedKey(1), 1)] = 100,
                [ScriptedWorkerRun.Nth(ScriptedWorkerRun.IsolatedKey(1), 2)] = 300,
            },
            RunDeadlines.Standard,
            ScriptedWorkerRun.SubsetAnswer(1, "W.C", Survived()),
            ScriptedWorkerRun.IsolatedAnswer(1, Killed("W.B"))
        );

        var execution = await run.ExecuteAsync(Roster, Plan(1, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.Killed("W.B"));
        await Assert.That(Runs(execution)).IsEqualTo("1:W.C 1:W.A,W.B,W.C");
        await Assert
            .That(execution.IsolatedRuns().Select(call => call.Pid).Distinct().Count())
            .IsEqualTo(2);
        await Assert
            .That(execution.IsolatedRuns().Select(call => call.Partial))
            .IsEquivalentTo([true, false], CollectionOrdering.Matching);
        await Assert
            .That(execution.Result.Timings.Single())
            .IsEqualTo(new MutantTiming(new MutantId(1), 400, 2, true));
    }

    /// <summary>先に試したテストの期限切れが変異のない同じ列の実行の後でも再現すれば全名簿なしに時間切れの検出とすること</summary>
    [Test]
    public async Task A_reproduced_timeout_of_the_likely_tests_settles_without_the_whole_roster()
    {
        using var run = ScriptedWorkerRun.WithScriptedTiming(
            new Dictionary<string, int>
            {
                [ScriptedWorkerRun.IsolatedKey(1)] = ScriptedWorkerRun.NeverAnswers,
            },
            new RunDeadlines(TimeSpan.Zero),
            ScriptedWorkerRun.IsolatedAnswer(ControlId, Survived())
        );

        var execution = await run.ExecuteAsync(Roster, Plan(1, 2));

        await Assert.That(execution.Verdict(1)).IsEqualTo(new MutantVerdict.TimedOut());
        await Assert.That(Runs(execution)).IsEqualTo("1:W.C -1:W.C 1:W.C");
    }

    /// <summary>名簿の連番で先に試すテストを指す隔離の計画</summary>
    private static MutantPlan Plan(int mutantId, params int[] likely) =>
        new(
            new MutantId(mutantId),
            new MutantExecution.Isolated([new(0), new(1), new(2)], BudgetMs)
            {
                Likely = new MutantExecution.Isolated(
                    [.. likely.Select(test => new TestIndex(test))],
                    BudgetMs
                )
                {
                    Partial = true,
                },
            }
        );

    /// <summary>隔離 process が受けた run での変異とテストの列</summary>
    private static string Runs(ScriptedExecution execution) =>
        string.Join(
            ' ',
            execution
                .IsolatedRuns()
                .Select(call => $"{call.MutantId}:{string.Join(',', call.TestIds)}")
        );

    /// <summary>一件のテストの失敗の応答</summary>
    private static WorkerResponse.RunCompleted Killed(string testId) =>
        new(WorkerContract.OutcomeKilled, testId, 1, 1, true);

    /// <summary>求めた全テストの成功の応答</summary>
    private static WorkerResponse.RunCompleted Survived() =>
        new(WorkerContract.OutcomeSurvived, null, 1, 1, true);
}
