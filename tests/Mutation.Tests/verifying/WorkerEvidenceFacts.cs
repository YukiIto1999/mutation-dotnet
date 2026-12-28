using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>プロトコル証跡の保存失敗を worker の結果へ反映する検査</summary>
public sealed class WorkerEvidenceFacts
{
    /// <summary>台本 worker が報告するテストの識別子</summary>
    private const string TestId = "Calc.Add";

    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>証跡の保存先が通常 file なら基準実行は失敗を返し次の対象は実行可能なこと</summary>
    /// <returns>実 process の基準観測を含む非同期検査</returns>
    [Test]
    public async Task An_invalid_evidence_directory_returns_a_baseline_failure_without_poisoning_the_next_target()
    {
        using var first = new ScriptedWorkerRun();
        var passed = new WorkerTestResult(
            TestId,
            TestId,
            1,
            WorkerContract.StatusPassed,
            [],
            0,
            []
        );
        using var next = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered([TestId])),
            ("batch-baseline", new WorkerResponse.Baselined([passed], [], 1)),
            ScriptedWorkerRun.BaselineAnswer(passed)
        );
        var blocked = Path.Combine(first.Launch.ResultsDirectory, "evidence");
        await File.WriteAllTextAsync(blocked, "not a directory");
        var workers = new WorkerRuns(first.Launch.Host);

        var failed = await workers.ObserveAsync(
            WithEvidence(first.Launch, blocked),
            1,
            VerificationMode.Review,
            false,
            CancellationToken.None
        );

        await Assert.That(failed.IsFailed(out var failure, out _)).IsTrue();
        var reason = (failure.Failure as PipelineFailure.WorkerFailed)?.Reason ?? "";
        await Assert.That(reason).Contains("worker evidence");
        await Assert.That(reason).Contains(blocked);

        var evidence = Path.Combine(next.Launch.ResultsDirectory, "evidence");
        var observed = await workers.ObserveAsync(
            WithEvidence(next.Launch, evidence),
            1,
            VerificationMode.Review,
            false,
            CancellationToken.None
        );
        await Assert.That(observed.IsFailed(out _, out _)).IsFalse();
        await Assert.That(Directory.GetFiles(evidence, "*.jsonl").Length).IsEqualTo(2);
    }

    /// <summary>共有側と隔離側の証跡を保存できないとき、後続の各計画も理由付きの未判定にすること</summary>
    /// <returns>両方の実行形の証跡を検査する非同期操作</returns>
    [Test]
    public async Task Evidence_failure_leaves_affected_matrix_plans_unjudged()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.SharedAnswer(
                2,
                new WorkerResponse.RunCompleted(WorkerContract.OutcomeSurvived, null, 1, 1, true)
            )
        );
        var evidence = Path.Combine(run.Launch.ResultsDirectory, "evidence");
        var roster = new TestRoster([TestId], [10]);
        var baseline = new BaselineProfile(
            [new TestCaseInfo(new TestIndex(0), TestId, 1, TestId)],
            roster,
            new CoverageMap(
                new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
                new HashSet<MutantId>(),
                null
            ),
            1
        );
        var workers = new WorkerRuns(run.Launch.Host);
        var result = await workers.ExecuteAsync(
            WithEvidence(run.Launch, evidence),
            baseline,
            AlternatingPlans(),
            1,
            detectionMatrix: true,
            _ => { },
            new ExecutionControl(
                (id, _) =>
                {
                    if (id.Value == 2)
                    {
                        Directory.Move(evidence, evidence + "-saved");
                        File.WriteAllText(evidence, "not a directory");
                    }
                },
                CancellationToken.None
            )
        );

        await Assert.That(result.Verdicts.Count).IsEqualTo(4);
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.Survived());
        foreach (var id in new[] { 1, 3, 4 })
        {
            var verdict = result.Verdicts[new MutantId(id)];
            var detail = verdict
                is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure }
                ? failure.Detail
                : "";
            await Assert.That(detail).Contains("worker evidence");
            await Assert.That(detail).Contains(evidence);
        }

        await Assert
            .That(
                result
                    .Timings.Where(timing => timing.Isolated)
                    .Select(timing => timing.MutantId.Value)
            )
            .IsEquivalentTo([1, 4]);
    }

    /// <summary>応答を待つ間に mutation が落ちても、待っていた要求が証跡に残っていること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task The_request_is_on_disk_while_its_answer_is_awaited()
    {
        using var fixture = new WorkerClientFacts.Fixture();
        var timing = new EvidenceWhileWaiting();
        using var client = await fixture.StartAsync(configure: launch =>
        {
            timing.Destination = Path.Combine(launch.ResultsDirectory, "evidence");
            return WithEvidence(launch, timing.Destination) with { Timing = timing };
        });

        await WorkerClientFacts.Fixture.OpenAsync(client);

        await Assert.That(timing.Seen).Contains("\"request\"");
        await Assert.That(timing.Seen).DoesNotContain("\"response\"");
    }

    /// <summary>新規 process の計画 1 と 4 の間に共有の計画 2 と 3 を置いた変異計画</summary>
    private static MutantPlan[] AlternatingPlans()
    {
        TestIndex[] order = [new(0)];
        return
        [
            new(new MutantId(1), new MutantExecution.Isolated(order, BudgetMs)),
            new(new MutantId(2), new MutantExecution.Resident(order, BudgetMs)),
            new(new MutantId(3), new MutantExecution.Resident(order, BudgetMs)),
            new(new MutantId(4), new MutantExecution.Isolated(order, BudgetMs)),
        ];
    }

    /// <summary>台本の起動情報に証跡の保存を指定した実行条件</summary>
    /// <param name="launch">台本 worker の起動情報</param>
    /// <param name="directory">証跡の保存先</param>
    /// <returns>証跡付きの起動情報</returns>
    private static WorkerLaunchPlan WithEvidence(WorkerLaunchPlan launch, string directory) =>
        launch with
        {
            Host = launch.Host with { EvidenceDirectory = directory },
        };

    /// <summary>応答を待ち始めた時点の証跡の中身を控える時計</summary>
    private sealed class EvidenceWhileWaiting : WorkerTiming
    {
        /// <summary>証跡の保存先</summary>
        public string Destination { get; set; } = "";

        /// <summary>応答を待ち始めた時点の証跡の中身</summary>
        public string Seen { get; private set; } = "";

        /// <inheritdoc />
        public override async Task<string?> WaitAsync(
            Task<string?> response,
            int processId,
            int sequence,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            using var reader = new StreamReader(
                new FileStream(
                    Directory.GetFiles(Destination, "*.jsonl").Single(),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite
                )
            );
            Seen = await reader.ReadToEndAsync(cancellation);
            return await base.WaitAsync(response, processId, sequence, timeout, cancellation);
        }
    }
}
