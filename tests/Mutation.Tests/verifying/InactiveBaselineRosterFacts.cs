using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>全変異が不活性な成果物の基準観測が元の成果物で成功した名簿の連番に揃うかの検査</summary>
/// <remarks>連番は変異ごとの被覆テストと判定の照合に使うので元と違う連番での観測は誤った判定のもと</remarks>
public sealed class InactiveBaselineRosterFacts
{
    /// <summary>元の成果物で成功した名簿の順</summary>
    private static readonly string[] Original = ["A", "B"];

    /// <summary>テスト A だけが被覆する変異</summary>
    private const int Covered = 5;

    /// <summary>発見した名簿が元と同じ集合なら元の順の連番で観測し違う集合なら観測を失敗にすること</summary>
    /// <param name="discovered">不活性な成果物で発見する名簿(コンマ区切り)</param>
    /// <param name="accepted">観測が成功するか</param>
    /// <returns>worker の基準観測を含む非同期検査</returns>
    [Test]
    [Arguments("B,A", true)]
    [Arguments("B,C", false)]
    public async Task A_rediscovered_roster_keeps_the_original_positions_or_fails(
        string discovered,
        bool accepted
    )
    {
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(discovered.Split(','))),
            .. Answers("A", "B", "C"),
        ]);

        var observed = await BaselineExecution.RunAsync(
            run.Launch,
            1,
            attributeCoverage: true,
            CancellationToken.None,
            Original
        );

        await Assert.That(observed.IsFailed(out var failure, out var profile)).IsEqualTo(!accepted);
        if (profile is not null)
        {
            await Assert
                .That(profile.Roster.Ids)
                .IsEquivalentTo(Original, TUnit.Assertions.Enums.CollectionOrdering.Matching);
            await Assert
                .That(profile.Coverage.CoveringTests(new MutantId(Covered)))
                .IsEquivalentTo([new TestIndex(0)]);
        }
        else
        {
            await Assert.That(failure.Failure).IsTypeOf<PipelineFailure.WorkerFailed>();
        }
    }

    /// <summary>元の名簿を照合できるホストではテストごとの被覆を一回で集め元の順から外れた応答を観測として採らないこと</summary>
    /// <param name="reordered">ホストが元と違う順で結果を返すか</param>
    /// <returns>worker の基準観測を含む非同期検査</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_native_roster_host_attributes_coverage_in_the_original_order(bool reordered)
    {
        (string, WorkerResponse)[] answers = reordered
            ? [Answer("A", Observed("B"), Observed("A", Covered)), Answer("B")]
            : Answers("A", "B");
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.InitAnswer(
                ScriptedWorkerRun.SharedInitKey,
                new WorkerResponse.Opened { SupportsUnfilteredRoster = true }
            ),
            (
                ScriptedWorkerRun.BatchBaselineKey,
                new WorkerResponse.Baselined([Observed("A"), Observed("B")], [], 2)
            ),
            .. answers,
        ]);

        var observed = await BaselineExecution.RunAsync(
            run.Launch,
            1,
            attributeCoverage: true,
            CancellationToken.None,
            Original
        );

        await Assert.That(observed.IsFailed(out _, out var profile)).IsEqualTo(reordered);
        if (profile is not null)
        {
            await Assert
                .That(profile.Coverage.CoveringTests(new MutantId(Covered)))
                .IsEquivalentTo([new TestIndex(0)]);
        }
    }

    /// <summary>求めたのと違う種類の対照や観測でない応答を理由付きで拒むこと</summary>
    [Test]
    [Arguments(false, "batch control")]
    [Arguments(true, "per-test coverage")]
    [Arguments(false, "応答がない")]
    public async Task A_baseline_must_supply_the_requested_kind_of_evidence(
        bool attributeCoverage,
        string reason
    )
    {
        double? otherKindMs = attributeCoverage ? 2 : null;
        WorkerResponse answer =
            reason == "応答がない"
                ? new WorkerResponse.Done()
                : new WorkerResponse.Baselined([Observed("A")], [], otherKindMs);
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(["A"])),
            ($"{WorkerCall.BaselineRequest}:A", answer)
        );

        var observed = await BaselineExecution.RunAsync(
            run.Launch,
            1,
            attributeCoverage,
            CancellationToken.None
        );

        await Assert.That(observed.IsFailed(out var failure, out _)).IsTrue();
        await Assert.That(((PipelineFailure.WorkerFailed)failure.Failure).Reason).Contains(reason);
    }

    /// <summary>
    /// テストごとの観測の台本
    /// 変異 Covered を被覆するテストは A だけ
    /// </summary>
    /// <param name="ids">台本を書くテストの識別子</param>
    /// <returns>台本の列</returns>
    private static (string, WorkerResponse)[] Answers(params string[] ids) =>
        [.. ids.Select(id => Answer(id, id == "A" ? Observed(id, Covered) : Observed(id)))];

    /// <summary>一テストの baseline に返す観測の列を定めた台本の一件</summary>
    /// <param name="id">台本のキーに使うテストの識別子</param>
    /// <param name="tests">返す観測の列</param>
    /// <returns>台本の一件</returns>
    private static (string, WorkerResponse) Answer(string id, params WorkerTestResult[] tests) =>
        ($"{WorkerCall.BaselineRequest}:{id}", new WorkerResponse.Baselined(tests, []));

    /// <summary>成功した一テストの観測</summary>
    /// <param name="id">テストの識別子</param>
    /// <param name="hits">被覆した変異の連番</param>
    /// <returns>成功の観測</returns>
    private static WorkerTestResult Observed(string id, params int[] hits) =>
        new(id, id, 1, WorkerContract.StatusPassed, hits, hits.Length, []);
}
