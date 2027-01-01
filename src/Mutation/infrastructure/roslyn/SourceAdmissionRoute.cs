using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>複数の単体編集を schemata と単体の source と拒否に振り分ける処理</summary>
internal sealed partial class SourceAdmission
{
    /// <summary>複数の単体編集それぞれの実行経路</summary>
    /// <remarks>
    /// まとめられる編集をまとめて検査し残りを一件ずつ並行に検査した後に拒否しなかった編集の generator の出力を確かめる処理
    /// analyzer を読み込めないか元版の型か member を compiler が解決できなければ拒否とも言えないので全て SDK ビルドへ回す処理
    /// </remarks>
    /// <param name="edits">元の文書と一か所を置き換えた文書の組</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>編集ごとの実行経路</returns>
    internal async Task<SourceRoute[]> RouteAsync(
        IReadOnlyList<(SyntaxTree Original, SyntaxTree Edited)> edits,
        CancellationToken cancellation
    )
    {
        var routes = new SourceRoute[edits.Count];
        if (Failed)
        {
            Array.Fill(routes, SourceRoute.Build);
            return routes;
        }

        var resolution = UnresolvedAsync(cancellation);
        var scopes = await ReachAsync(cancellation).ConfigureAwait(false);
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Environment.ProcessorCount,
            CancellationToken = cancellation,
        };
        var requires = await RejectedAsync(edits, scopes, parallel).ConfigureAwait(false);
        if (await resolution.ConfigureAwait(false) || Failed)
        {
            Array.Fill(routes, SourceRoute.Build);
            return routes;
        }

        await Parallel
            .ForEachAsync(
                Enumerable.Range(0, edits.Count),
                parallel,
                (i, token) =>
                {
                    routes[i] = (requires[i], GeneratorInputs) switch
                    {
                        (true, _) => SourceRoute.Rejected,
                        (_, { } inputs)
                            when inputs.RequiresSource(edits[i].Original, edits[i].Edited, token) =>
                            SourceRoute.Build,
                        _ => SourceRoute.Schemata,
                    };
                    return ValueTask.CompletedTask;
                }
            )
            .ConfigureAwait(false);
        return routes;
    }

    /// <summary>
    /// 範囲と全体の検査で拒否したかを示す編集ごとの印
    /// まとめられる編集はまとめて検査し決められない編集は一件ずつ検査した結果
    /// </summary>
    /// <param name="edits">元の文書と一か所を置き換えた文書の組</param>
    /// <param name="scopes">範囲ごとの analyzer</param>
    /// <param name="parallel">並行の度合いと取り消しの要求</param>
    /// <returns>拒否した編集の位置で真の配列</returns>
    private async Task<bool[]> RejectedAsync(
        IReadOnlyList<(SyntaxTree Original, SyntaxTree Edited)> edits,
        AdmissionReach scopes,
        ParallelOptions parallel
    )
    {
        var requires = new bool[edits.Count];
        var candidates = new Batched?[edits.Count];
        await Parallel
            .ForEachAsync(
                Enumerable.Range(0, edits.Count),
                parallel,
                (i, token) =>
                {
                    candidates[i] = Batchable(i, edits[i].Original, edits[i].Edited, scopes, token);
                    return ValueTask.CompletedTask;
                }
            )
            .ConfigureAwait(false);

        var single = new ConcurrentQueue<int>(
            Enumerable.Range(0, edits.Count).Where(i => candidates[i] is null)
        );
        var wide = await CheckBatchesAsync(
                candidates.OfType<Batched>(),
                requires,
                single,
                scopes,
                parallel
            )
            .ConfigureAwait(false);
        await SettleWideAsync(wide, requires, single, scopes, parallel).ConfigureAwait(false);
        await Parallel
            .ForEachAsync(
                single,
                parallel,
                async (i, token) =>
                    requires[i] =
                        await RejectionAsync(edits[i].Original, edits[i].Edited, scopes, token)
                            .ConfigureAwait(false)
                            is not null
            )
            .ConfigureAwait(false);
        return requires;
    }
}
