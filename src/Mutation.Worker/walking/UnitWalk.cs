using System.Diagnostics;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の単位を走らせる、ホストに共通の手順</summary>
/// <remarks>
/// 単位は xUnit v2 ではテスト一件、VSTest と MTP では test class で、単位のテストは一回の実行要求で直列に走る
/// 直列の対照と各歩は同じ単位で走らせるので、単位の中の fixture と hook の寿命は対照と揃う
/// </remarks>
/// <param name="accessor">変異 assembly の切替クラスへの操作</param>
/// <param name="walk">照合する process の状態の基準</param>
/// <param name="execute">単位のテストを今の活性化のまま走らせた観測。引数は単位、最初の失敗で打ち切るか、テストの開始ごとの処理</param>
internal sealed class UnitWalk(SwitchAccessor accessor, WalkState walk, Func<IReadOnlyList<string>, bool, Action?, RunObservation> execute)
{
    /// <summary>一つの単位を今の process の状態から走らせ、照合の指定に従って状態を比べる</summary>
    /// <param name="request">単位と変異と照合の指定</param>
    /// <param name="known">発見したテストの一意識別子か</param>
    /// <returns>実行と照合の結果。走らせられないときは理由付きの失敗</returns>
    internal WorkerResponse Step(WorkerRequest.Step request, Func<string, bool> known)
    {
        if (HostEnvironment.IsPreactivated)
        {
            return new WorkerResponse.Failed("a preactivated host does not run units with state observation");
        }

        if (TestSelection.Problem(request.TestIds, known) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        if (request.Observe && !walk.Fresh)
        {
            if (request.MutantId >= 0)
            {
                return new WorkerResponse.Failed("the reference state was not observed before the mutant step");
            }

            walk.Capture();
        }

        var stopwatch = Stopwatch.StartNew();
        accessor.Activate(request.MutantId, request.HitLimit ?? long.MaxValue);
        var observation = execute(request.TestIds, true, null);
        var reached = accessor.TakeReached();
        accessor.Activate(-1, long.MaxValue);
        var settled = RunOutcomes.Settle(observation, stopwatch.Elapsed.TotalMilliseconds, reached);
        if (settled is not WorkerResponse.RunCompleted completed)
        {
            walk.Invalidate();
            return settled;
        }

        return new WorkerResponse.Stepped(completed.Outcome, completed.Ms, completed.Reached, completed.FailedTestIds ?? [], Observe(request));
    }

    /// <summary>単位ごとに一回ずつ直列に走らせた不活性の対照</summary>
    /// <remarks>
    /// 単位の実行中の到達は、テストの境界の外 (class の初期化など) も含めて単位の全テストに帰属させる。単位の外の到達だけをテストの外の到達にする
    /// probe 回数は単位の中のテスト一件あたりの最大を単位の先頭のテストに持たせ、上限の算出に使わせる
    /// </remarks>
    /// <param name="units">走らせる順の単位</param>
    /// <param name="name">一意識別子からテストの表示名への対応</param>
    /// <param name="shared">単位の外の fixture や hook をほかのテストと共有するテスト</param>
    /// <returns>全テストの結果と単位の順。どれかの単位で全テストの成功を観測できなければ失敗</returns>
    internal WorkerResponse Baseline(IReadOnlyList<IReadOnlyList<string>> units, Func<string, string> name, IReadOnlyList<string> shared)
    {
        accessor.StartCoverage();
        var ambient = new HashSet<int>();
        var results = new List<WorkerTestResult>();
        try
        {
            foreach (var unit in units)
            {
                ambient.UnionWith(accessor.DrainHits());
                ambient.UnionWith(accessor.DrainStaticHits());
                accessor.TakeHitCount();
                if (Control(unit, name, ambient) is not { } observed)
                {
                    return new WorkerResponse.Failed($"the serial control did not pass every test of the unit starting with {unit[0]}");
                }

                results.AddRange(observed);
            }
        }
        finally
        {
            accessor.Activate(-1, long.MaxValue);
        }

        return new WorkerResponse.Baselined(results, ambient.ToArray()) { WalkUnits = units, SharedFixtureTests = shared };
    }

    /// <summary>一つの単位の不活性の実行と、単位の全テストへの観測の帰属。全テストの成功を観測できなければ不在</summary>
    private WorkerTestResult[]? Control(IReadOnlyList<string> unit, Func<string, string> name, HashSet<int> ambient)
    {
        long peak = 0;
        var stopwatch = Stopwatch.StartNew();
        var observation = execute(unit, false, () => peak = Math.Max(peak, accessor.TakeHitCount()));
        var ms = stopwatch.Elapsed.TotalMilliseconds;
        peak = Math.Max(peak, accessor.TakeHitCount());
        if (RunOutcomes.Settle(observation, ms, false) is not WorkerResponse.RunCompleted { Outcome: WorkerContract.OutcomeSurvived })
        {
            return null;
        }

        var hits = accessor.DrainHits();
        var statics = accessor.DrainStaticHits();
        ambient.UnionWith(statics);
        return unit.Select((id, i) => new WorkerTestResult(id, name(id), ms / unit.Count, true, hits, i == 0 ? peak : 0, statics,
            WorkerContract.StatusPassed)).ToArray();
    }

    /// <summary>照合の指定に従う基準の更新と、基準からの変化</summary>
    private IReadOnlyList<string> Observe(WorkerRequest.Step request)
    {
        if (!request.Observe)
        {
            walk.Invalidate();
            return [];
        }

        return request.MutantId < 0 ? walk.Advance() : walk.Compare();
    }
}
