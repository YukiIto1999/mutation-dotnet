using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>三件のテストを持つ証明付き共有実行の台本と受けた一歩の記述</summary>
internal static class WalkScript
{
    /// <summary>台本 worker の即時応答に対する実行時間予算</summary>
    private const double BudgetMs = 30_000;

    /// <summary>名簿の三件のテスト</summary>
    internal static readonly string[] Ids = ["W.A", "W.B", "W.C"];

    /// <summary>三件のテストの名簿</summary>
    internal static readonly TestRoster Roster = new(Ids, [10, 10, 10]);

    /// <summary>順をたどる worker の開設</summary>
    internal static readonly (string, WorkerResponse) Steppable = ScriptedWorkerRun.InitAnswer(
        ScriptedWorkerRun.SharedInitKey,
        new WorkerResponse.Opened()
    );

    /// <summary>一件ずつの実行の台本の一件</summary>
    internal static (string, WorkerResponse) Step(
        int mutantId,
        string testId,
        WorkerResponse answer
    ) => ($"step:{mutantId}:{testId}", answer);

    /// <summary>一件ずつの実行の応答</summary>
    internal static WorkerResponse.Stepped Stepped(
        string outcome,
        bool reached = true,
        string? failed = null,
        string? changes = null,
        string? libraryChanges = null,
        int executed = 1
    ) =>
        new(
            outcome,
            1,
            reached,
            failed is null ? [] : [failed],
            changes is null ? [] : [changes],
            libraryChanges is null ? [] : [libraryChanges],
            executed
        );

    /// <summary>名簿の連番で被覆テストを指す証明付きの計画</summary>
    internal static MutantPlan Certified(int mutantId, params int[] observers) =>
        new(
            new MutantId(mutantId),
            new MutantExecution.Certified(
                observers.Select(i => new TestIndex(i)).ToArray(),
                new MutantExecution.Isolated([new(0), new(1), new(2)], BudgetMs)
            )
        );

    /// <summary>名簿の連番で被覆テストを指し新規 process に回したときに被覆テストを先に試す証明付きの計画</summary>
    internal static MutantPlan TryingObserversFirst(int mutantId, params int[] observers)
    {
        var plan = Certified(mutantId, observers);
        var certified = (MutantExecution.Certified)plan.Execution;
        var likely = new MutantExecution.Isolated(certified.Observers, certified.Fallback.BudgetMs);
        return plan with
        {
            Execution = certified with { Fallback = certified.Fallback with { Likely = likely } },
        };
    }

    /// <summary>名簿の連番で順を指しテスト一件ずつを単位とする直列の対照の観測</summary>
    internal static WalkBasis Walk(params int[] order) =>
        Units([.. order.Select(i => new[] { i })]);

    /// <summary>名簿の連番の組で単位の順を指す直列の対照の観測</summary>
    internal static WalkBasis Units(params int[][] units) =>
        new(
            [
                .. units.Select(unit =>
                    (IReadOnlyList<TestIndex>)[.. unit.Select(i => new TestIndex(i))]
                ),
            ],
            new CoverageMap(
                new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
                new HashSet<MutantId>(),
                null
            ),
            Roster,
            Ids.Select((id, i) => new TestCaseInfo(new TestIndex(i), id, 1, id)).ToArray(),
            new HashSet<TestIndex>()
        );

    /// <summary>受けた step の照合の指定と変異とテスト</summary>
    internal static string[] Steps(ScriptedExecution execution) =>
        execution.Calls.Where(call => call.Request == "step").Select(Describe).ToArray();

    /// <summary>一件の step の記述</summary>
    internal static string Describe(WorkerCall call) =>
        $"{call.Mode}:{call.MutantId}:{string.Join(",", call.TestIds)}";
}
