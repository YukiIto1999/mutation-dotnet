using System.Diagnostics;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>証明付き共有実行の単位を走らせる、ホストに共通の手順</summary>
/// <remarks>
/// 単位は fixture や hook の寿命を保つ最小のまとまりで、ホストが決める。単位のテストは一回の実行要求で直列に走る
/// 直列の対照と各歩は同じ単位で走らせるので、単位の中の fixture と hook の寿命は対照と揃う
/// TUnit は初回の実行要求で console の差し替えや trace の listener の追加をし、test class ごとの発見と data source の列挙を process で一度だけ行う。
/// そこで、テストを一件も走らせない実行で基盤を整えてから最初の状態を採り、直列の対照ではテストの文脈の外の到達をテストの外の到達にする。
/// 列挙は変異の下でやり直されないので、列挙の中で通る変異は証明できない
/// </remarks>
/// <param name="accessor">変異 assembly の切替クラスへの操作</param>
/// <param name="walk">照合する process の状態の基準</param>
/// <param name="execute">単位のテストを今の活性化のまま走らせた観測。引数は単位、最初の失敗で打ち切るか、テストの開始ごとの処理</param>
/// <param name="hooks">発見を process で一度だけするテスト基盤の手段。それ以外のホストでは不在</param>
internal sealed class UnitWalk(
    SwitchAccessor accessor,
    WalkState walk,
    Func<IReadOnlyList<string>, bool, Action?, RunObservation> execute,
    UnitHooks? hooks = null
)
{
    /// <summary>この process でテスト基盤への実行要求を一度でも出したか</summary>
    private bool started;

    /// <summary>一つの単位を今の process の状態から走らせ、照合の指定に従って状態を比べる</summary>
    /// <param name="request">単位と変異と照合の指定</param>
    /// <param name="known">発見したテストの一意識別子か</param>
    /// <returns>実行と照合の結果。走らせられないときは理由付きの失敗</returns>
    internal WorkerResponse Step(WorkerRequest.Step request, Func<string, bool> known)
    {
        if (accessor.Preactivated is not null)
        {
            return new WorkerResponse.Failed(
                "a preactivated host does not run units with state observation"
            );
        }

        if (TestSelection.Problem(request.TestIds, known) is { } problem)
        {
            return new WorkerResponse.Failed(problem);
        }

        if (request.Observe && !walk.Fresh)
        {
            if (request.MutantId >= 0)
            {
                return new WorkerResponse.Failed(
                    "the reference state was not observed before the mutant step"
                );
            }

            if (!started && hooks is not null && !hooks.Prime())
            {
                return new WorkerResponse.Failed(
                    "the test platform could not be started without running a test"
                );
            }

            walk.Capture();
        }

        started = true;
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

        var delta = Observe(request);
        return new WorkerResponse.Stepped(
            completed.Outcome,
            completed.Ms,
            completed.Reached,
            completed.FailedTestIds ?? [],
            delta.Program,
            delta.Library,
            completed.ExecutedTests
        );
    }

    /// <summary>単位ごとに一回ずつ直列に走らせた不活性の対照</summary>
    /// <remarks>
    /// 単位の実行中の到達は、テストの境界の外 (class の初期化など) も含めて単位の全テストに帰属させる。単位の外の到達だけをテストの外の到達にする。
    /// ただし発見を process で一度だけするテスト基盤では、単位の実行中でもテストの文脈の外の到達をテストの外の到達にする
    /// probe 回数は単位の中のテスト一件あたりの最大を単位の先頭のテストに持たせ、上限の算出に使わせる
    /// </remarks>
    /// <param name="request">走らせるテストと所要時間</param>
    /// <param name="keys">テストの属する単位</param>
    /// <param name="name">一意識別子からテストの表示名への対応</param>
    /// <param name="shared">単位の外の fixture や hook をほかのテストと共有するテスト</param>
    /// <returns>全テストの結果と単位の順。どれかの単位で全テストの成功を観測できなければ失敗</returns>
    internal WorkerResponse SerialControl(
        WorkerRequest.SerialControl request,
        UnitKeys keys,
        Func<string, string> name,
        IReadOnlyList<string> shared
    )
    {
        accessor.StartCoverage();
        if (hooks is not null && (hooks.Owner is null || accessor.ObserveHits is null))
        {
            return new WorkerResponse.Failed(
                "the test platform discovers once per process, but hits outside tests cannot be told apart from test hits"
            );
        }

        if (!started && hooks is not null && !hooks.Prime())
        {
            return new WorkerResponse.Failed(
                "the test platform could not be started without running a test"
            );
        }

        started = true;
        var ambient = new HashSet<int>();
        var results = new List<WorkerTestResult>();
        var units = WalkOrder.Arrange(request, keys);
        try
        {
            foreach (var unit in units)
            {
                ambient.UnionWith(accessor.DrainHits());
                ambient.UnionWith(accessor.DrainStaticHits());
                accessor.TakeHitCount();
                if (Control(unit, name, ambient) is not { } observed)
                {
                    return new WorkerResponse.Failed(
                        $"the serial control did not pass every test of the unit starting with {unit[0]}"
                    );
                }

                results.AddRange(observed);
            }
        }
        finally
        {
            accessor.Activate(-1, long.MaxValue);
        }

        return new WorkerResponse.SerialControlled(results, ambient.ToArray(), units, shared);
    }

    /// <summary>一つの単位の不活性の実行と、単位の全テストへの観測の帰属。全テストの成功を観測できなければ不在</summary>
    /// <remarks>テストの持ち主を読める基盤では、テストの外の hit と static 初期化中の hit を、どの単位からも確かめられない到達として ambient に加える</remarks>
    private WorkerTestResult[]? Control(
        IReadOnlyList<string> unit,
        Func<string, string> name,
        HashSet<int> ambient
    )
    {
        long peak = 0;
        var count = accessor.MutantCount;
        var inside = new ContextHits(count);
        var outside = new ContextHits(count);
        var owner = hooks?.Owner;
        var observe = owner is null ? null : accessor.ObserveHits;
        observe?.Invoke(
            (site, inStatic) => (owner!() is null ? outside : inside).Record(site, inStatic)
        );
        var stopwatch = Stopwatch.StartNew();
        RunObservation observation;
        try
        {
            observation = execute(
                unit,
                false,
                () => peak = Math.Max(peak, accessor.TakeHitCount())
            );
        }
        finally
        {
            observe?.Invoke(null);
        }

        var ms = stopwatch.Elapsed.TotalMilliseconds;
        peak = Math.Max(peak, accessor.TakeHitCount());
        if (
            RunOutcomes.Settle(observation, ms, false)
            is not WorkerResponse.RunCompleted { Outcome: WorkerContract.OutcomeSurvived }
        )
        {
            return null;
        }

        var (insideHits, insideStatics, insideProbes) = inside.Snapshot();
        var (outsideHits, outsideStatics, outsideProbes) = outside.Snapshot();
        int[] hits = [.. accessor.DrainHits().Union(insideHits).Union(outsideHits)];
        int[] statics = [.. accessor.DrainStaticHits().Union(insideStatics).Union(outsideStatics)];
        peak = Math.Max(peak, insideProbes + outsideProbes);
        ambient.UnionWith(statics);
        ambient.UnionWith(outsideHits);
        return unit.Select(
                (id, i) =>
                    new WorkerTestResult(
                        id,
                        name(id),
                        ms / unit.Count,
                        WorkerContract.StatusPassed,
                        hits,
                        i == 0 ? peak : 0,
                        statics
                    )
            )
            .ToArray();
    }

    /// <summary>照合の指定に従う基準の更新と、基準からの変化</summary>
    private StateDelta Observe(WorkerRequest.Step request)
    {
        if (!request.Observe)
        {
            walk.Invalidate();
            return StateDelta.None;
        }

        return request.MutantId < 0 ? walk.Advance() : walk.Compare();
    }
}

/// <summary>初回の実行要求で基盤を整え、test class ごとの発見と data source の列挙を process で一度だけするテスト基盤の、証明付き共有実行の手段</summary>
/// <param name="Prime">テストを一件も走らせずに基盤を整える実行。整えられれば真</param>
/// <param name="Owner">今の非同期文脈で走っているテストの一意識別子。テストの外では不在。読めない基盤では不在</param>
internal sealed record UnitHooks(Func<bool> Prime, Func<string?>? Owner);
