using System.Collections.ObjectModel;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一括生成で判定できない候補だけを同じ鍵の単体ソースと native runner の観測で確定する処理</summary>
/// <remarks>
/// 先に使う検査器は対象を compile した build の csc と同じ compiler の検査器
/// 作業領域を作らずに検査器で編集の compile の失敗を確かめるとともに受け入れた変異の assembly を書かせる手順
/// 変異で変わる全ての assembly を検査器が書けた場合は配備済みのテスト出力のそれらを差し替えて全テストを実行し変異を判定
/// 対象外でない鍵付きの候補が残っていれば対象の元の build と全テストの実行を一度だけ行い各候補を同じ作業領域で編集を当てた増分 build で判定
/// </remarks>
internal static partial class SourceFallback
{
    /// <summary>単体検査と配備済みの元のテストの対照の子 process 一つの期限の下限</summary>
    private static readonly TimeSpan MinimumTimeout = TimeSpan.FromMinutes(10);

    /// <summary>この走行の build の所要時間を基に子 process 一つの期限を決める倍数</summary>
    /// <remarks>基準経路は対象とテストを写した作業領域で一から build するので同じ負荷のもとでかかる時間は走行の build と同程度</remarks>
    private const int BuildMultiple = 3;

    /// <summary>
    /// 単体検査と配備済みの元のテストの対照で使う子 process 一つの期限
    /// 下限とこの走行の build の所要時間の倍数を比べて大きい方
    /// </summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <returns>子 process 一つの期限</returns>
    internal static TimeSpan Timeout(PipelineSession session) =>
        session.BuildElapsed * BuildMultiple is var scaled && scaled > MinimumTimeout
            ? scaled
            : MinimumTimeout;

    /// <summary>単体の source での候補の判定と対象結果への合流</summary>
    /// <param name="engine">基準経路(使えなければ不在)</param>
    /// <param name="workerRuns">差し替えたテスト出力を実行する worker の起動</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="candidates">この回で判定する一件以上の候補</param>
    /// <param name="baseline">全件が成功した元の全テストの観測</param>
    /// <param name="record">確定した判定の追記先(複数の lane からの呼び出し)</param>
    /// <returns>候補の判定を足した対象結果</returns>
    public static async Task<TargetResult> CompleteAsync(
        ReplayReference? engine,
        IWorkerRuns workerRuns,
        PipelineSession session,
        PreparedTarget target,
        TargetResult state,
        Mutant[] candidates,
        BaselineProfile baseline,
        Action<MutantId, MutantVerdict> record
    )
    {
        var batch = $"source/{Guid.NewGuid():N}";
        var emit = Path.Combine(session.Layout.WorkDirectory, "emit", Guid.NewGuid().ToString("N"));
        try
        {
            var probed = await ProbeAsync(engine, session, target, candidates, emit, record)
                .ConfigureAwait(false);
            var compiled = Emitted(candidates, probed);
            IReadOnlyDictionary<
                MutantId,
                (MutantVerdict Verdict, string Report, DetectionRow? Row)
            > swapped = ReadOnlyDictionary<
                MutantId,
                (MutantVerdict Verdict, string Report, DetectionRow? Row)
            >.Empty;
            string? absence = null;
            if (compiled.Length > 0)
            {
                (swapped, absence) = await SwapAsync(
                        Swapping(engine!, workerRuns, session, target, baseline, batch),
                        compiled,
                        record
                    )
                    .ConfigureAwait(false);
            }

            session.Progress(Routed(session, candidates, probed, swapped, absence));
            return await JoinAsync(
                    engine,
                    session,
                    target,
                    state,
                    candidates,
                    baseline.Tests,
                    probed,
                    swapped,
                    batch,
                    record
                )
                .ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(emit))
            {
                Directory.Delete(emit, recursive: true);
            }
        }
    }

    /// <summary>変異で変わる全ての assembly を検査器が書けて差し替えで判定できる候補</summary>
    /// <param name="candidates">この回で判定する候補</param>
    /// <param name="probed">検査器の結果</param>
    /// <returns>候補の順に並ぶ変異と検査器が書いた assembly の組</returns>
    private static (Mutant Mutant, IReadOnlyList<CompiledAssembly> Outputs)[] Emitted(
        Mutant[] candidates,
        IReadOnlyDictionary<MutantId, ProbeOutcome> probed
    ) =>
        candidates
            .Select(mutant =>
                (
                    Mutant: mutant,
                    Branch: probed.GetValueOrDefault(mutant.Id) as ProbeOutcome.Emitted
                )
            )
            .Where(pair => pair.Branch is not null)
            .Select(pair => (pair.Mutant, pair.Branch!.Outputs))
            .ToArray();

    /// <summary>単体検査の一つの段で終えた件数の進行を間引いて通知する仕組み</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="total">この段で扱う候補の件数</param>
    /// <param name="describe">終えた件数と総数からの出来事</param>
    private sealed class StageProgress(
        PipelineSession session,
        int total,
        Func<int, int, RunProgress> describe
    )
    {
        /// <summary>終えた件数を伝える間引き</summary>
        private readonly ProgressCadence cadence = new(total, TimeProvider.System);

        /// <summary>終えた件数</summary>
        private int done;

        /// <summary>終えた件数への一件の加算と区切りでの通知</summary>
        /// <remarks>走行を取り消した後の候補は判定せずに通り過ぎるだけなので終えた件数に入れない扱い</remarks>
        public void Step()
        {
            if (session.Cancellation.IsCancellationRequested)
            {
                return;
            }
            var count = Interlocked.Increment(ref done);
            if (cadence.Due(count))
            {
                session.Progress(describe(count, total));
            }
        }
    }

    /// <summary>報告の置き場を基準として区切りを `/` にした相対 path</summary>
    private static string Relative(PipelineSession session, string path) =>
        Path.GetRelativePath(session.Layout.ReportsDirectory, path)
            .Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>単体検査一件・共有の元の build・配備済みの元のテストの対照における報告の出力先と報告が参照しない中間物の置き場</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="batch">報告の置き場の中でこの対象の単体検査を指す相対 path</param>
    /// <param name="name">変異の連番か共有の元の build の名前か配備済みの対照の名前</param>
    /// <returns>
    /// 報告の置き場の下の出力先
    /// 今回専用の中間物の置き場があればその下の置き場
    /// </returns>
    internal static (string Output, string? Diagnostics) Placement(
        PipelineSession session,
        string batch,
        string name
    )
    {
        var relative = $"{batch}/{name}";
        return (
            Path.Combine(session.Layout.ReportsDirectory, relative),
            session.Layout.ScratchDirectory is { } scratch ? Path.Combine(scratch, relative) : null
        );
    }

    /// <summary>static 初期化文脈の除外を指定した走行で判定から外す変異かどうか</summary>
    internal static bool Excluded(PipelineSession session, Mutant mutant) =>
        session.Request.Execution.ExcludeStatic && mutant.InStaticContext;

    /// <summary>
    /// 配備済みのテストの元の名簿が使う TRX 識別子の報告用名前空間
    /// 元の名簿に対応しない単体結果も使う名前空間
    /// </summary>
    internal static string ReportId(string id) => $"reference/trx/{id}";

    /// <summary>
    /// 基準経路で確認できなかった結果
    /// score の分母から外して完了とはしない扱い
    /// </summary>
    private static MutantVerdict.Unjudged Unknown(string reason) =>
        new(new UnjudgedCause.RunnerFailure(reason));
}
