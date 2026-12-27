using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>member の中に閉じた複数の単体編集をまとめた検査</summary>
/// <remarks>
/// member の本体の束縛と member 範囲の analyzer は他の member の本体を読まないので、member ごとに一つずつ選んだ編集を一つの compilation に入れても、各 member の範囲の診断は単独の編集と同じになる
/// 文書範囲の analyzer があるか、元の文書に抑止器で外し得る Error があれば一つの組に一文書一編集とし、その文書の診断と抑止は単独の編集と同じになる
/// 型の範囲の analyzer があれば一つの組に一つの最も外側の型 (全ての partial 宣言を含む) に一編集とし、その型の宣言の診断は単独の編集と同じになる
/// 識別子を消す編集 (全体検査が要る編集) の全体検査は、範囲の検査を通った後に、置き換えの範囲が文書の中で重ならない編集を一つの組にまとめて行う
/// generator の出力は、範囲と全体の検査で拒否しなかった編集だけを一件ずつ確かめる。拒否は生成の検査と範囲の検査の論理和なので、順を入れ替えても結論は同じ
/// まとめた検査で範囲の外の診断か、文書単位で抑止を確かめられない Error を見たら、その編集は一件ずつの検査に回す
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>範囲の検査で一つの compilation にまとめる編集の数の上限</summary>
    private const int BatchLimit = 64;

    /// <summary>まとめた検査の結論</summary>
    private enum BatchVerdict
    {
        /// <summary>範囲の検査を通った</summary>
        Admitted,

        /// <summary>build を失敗させる診断が範囲に出る</summary>
        Rejected,

        /// <summary>まとめた検査では決められず、一件ずつ検査する</summary>
        Undecided,
    }

    /// <summary>複数の単体編集それぞれの実行経路</summary>
    /// <remarks>
    /// まとめられる編集をまとめて検査し、残りを一件ずつ並行に検査し、拒否しなかった編集の generator の出力を確かめる。
    /// analyzer を読み込めないか、元版の型か member を compiler が解決できなければ、拒否とも言えないので全て SDK ビルドへ回す
    /// </remarks>
    /// <param name="edits">元の文書と、一か所を置き換えた文書の組</param>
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

        var requires = new bool[edits.Count];
        var resolution = UnresolvedAsync(cancellation);
        var scopes = await ReachAsync(cancellation).ConfigureAwait(false);
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Environment.ProcessorCount,
            CancellationToken = cancellation,
        };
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

    /// <summary>まとめられる編集の範囲の検査。拒否は記録し、決められない編集は一件ずつの検査へ回す</summary>
    /// <returns>範囲の検査を通り、全体検査の要る編集</returns>
    private async Task<IReadOnlyCollection<Batched>> CheckBatchesAsync(
        IEnumerable<Batched> batched,
        bool[] requires,
        ConcurrentQueue<int> single,
        AdmissionReach reach,
        ParallelOptions parallel
    )
    {
        var wide = new ConcurrentQueue<Batched>();
        await Parallel
            .ForEachAsync(
                Rounds(batched, !reach.Document.IsEmpty),
                parallel,
                async (batch, token) =>
                {
                    var verdicts = await CheckBatchAsync(batch, reach, token).ConfigureAwait(false);
                    for (var k = 0; k < batch.Length; k++)
                    {
                        if (verdicts[k] == BatchVerdict.Undecided)
                            single.Enqueue(batch[k].Index);
                        else if (verdicts[k] == BatchVerdict.Rejected)
                            requires[batch[k].Index] = true;
                        else if (batch[k].Touched is not null)
                            wide.Enqueue(batch[k]);
                    }
                }
            )
            .ConfigureAwait(false);
        return wide;
    }

    /// <summary>まとめて検査してよい編集か。よければその記録</summary>
    private Batched? Batchable(
        int index,
        SyntaxTree original,
        SyntaxTree edited,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        var scope = EditScope.Of(original, edited, cancellation);
        if (scope is not { Member: { } member, Change: { } change })
            return null;
        var type = reach.Type.IsEmpty
            ? null
            : Name(
                Enclosing(
                    ordinary.GetSemanticModel(original),
                    OriginalSpan(member, change),
                    cancellation
                )
            );
        var suppressing = HasSuppressible(original, cancellation);
        if (!scope.RemovesReferences || (!reach.CompilerWide && reach.Whole.IsEmpty))
            return new Batched(index, original, edited, change, member, null, suppressing, type);
        return Touched(original, edited, member, change, cancellation) is { } touched
            ? new Batched(index, original, edited, change, member, touched, suppressing, type)
            : null;
    }

    /// <summary>member か文書ごとに一つずつ、型の範囲の検査があれば最も外側の型ごとにも一つずつ編集を選び、一つの組を上限の数までに分けた組の列</summary>
    /// <param name="batched">まとめて検査してよい編集</param>
    /// <param name="perDocument">文書範囲の analyzer があり、一つの組に一文書一編集とするか。抑止器で外し得る Error を含む文書の編集は常に一文書一編集</param>
    private static IEnumerable<Batched[]> Rounds(IEnumerable<Batched> batched, bool perDocument)
    {
        var pending = batched.ToList();
        while (pending.Count > 0)
        {
            var slots = new HashSet<(SyntaxTree, int)>();
            var types = new HashSet<string>(StringComparer.Ordinal);
            var round = new List<Batched>();
            var rest = new List<Batched>();
            foreach (var edit in pending)
            {
                var slot = (
                    edit.Original,
                    perDocument || edit.Suppressible ? 0 : edit.Member.Start
                );
                if (slots.Contains(slot) || (edit.Type is { } type && !types.Add(type)))
                {
                    rest.Add(edit);
                    continue;
                }

                slots.Add(slot);
                round.Add(edit);
            }

            foreach (var chunk in round.Chunk(BatchLimit))
            {
                yield return chunk;
            }

            pending = rest;
        }
    }

    /// <summary>一つの組の編集を全て入れた compilation での、各 member の範囲の検査</summary>
    private async Task<BatchVerdict[]> CheckBatchAsync(
        Batched[] batch,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        var verdicts = new BatchVerdict[batch.Length];
        if (Combine(batch, cancellation) is not var (modified, trees, spans))
        {
            Array.Fill(verdicts, BatchVerdict.Undecided);
            return verdicts;
        }

        var models = trees.ToDictionary(
            pair => pair.Key,
            pair => modified.GetSemanticModel(pair.Value)
        );
        for (var k = 0; k < batch.Length; k++)
        {
            verdicts[k] = CompilerVerdict(models[batch[k].Original], spans[k], cancellation);
        }

        await SuppressionVerdictsAsync(modified, trees, batch, verdicts, reach, cancellation)
            .ConfigureAwait(false);
        if (!reach.Member.IsEmpty)
        {
            var analysis = modified.WithAnalyzers(reach.Member, options!);
            for (var k = 0; k < batch.Length; k++)
            {
                if (verdicts[k] != BatchVerdict.Admitted)
                    continue;
                var model = models[batch[k].Original];
                var result = await analysis
                    .GetAnalysisResultAsync(model, spans[k], cancellation)
                    .ConfigureAwait(false);
                verdicts[k] = AnalyzerVerdict(
                    result.GetAllDiagnostics(),
                    model.SyntaxTree,
                    spans[k]
                );
            }
        }

        if (!reach.Document.IsEmpty)
        {
            await DocumentVerdictsAsync(modified, trees, batch, verdicts, reach, cancellation)
                .ConfigureAwait(false);
        }

        if (!reach.Type.IsEmpty)
        {
            await TypeVerdictsAsync(
                    modified.WithAnalyzers(reach.Type, options!),
                    trees,
                    spans,
                    batch,
                    verdicts,
                    cancellation
                )
                .ConfigureAwait(false);
        }

        return verdicts;
    }

    /// <summary>範囲の検査を通った編集ごとの、編集を含む最も外側の型の全ての宣言の検査。組には一つの型に一編集しかないので、型の宣言の診断はその編集のもの</summary>
    private async Task TypeVerdictsAsync(
        CompilationWithAnalyzers analysis,
        Dictionary<SyntaxTree, SyntaxTree> trees,
        TextSpan[] spans,
        Batched[] batch,
        BatchVerdict[] verdicts,
        CancellationToken cancellation
    )
    {
        for (var k = 0; k < batch.Length; k++)
        {
            if (
                verdicts[k] == BatchVerdict.Admitted
                && (
                    await TypeRejectionAsync(
                            analysis,
                            trees[batch[k].Original],
                            spans[k],
                            cancellation
                        )
                        .ConfigureAwait(false)
                        is not null
                    || Volatile.Read(ref analyzerFailed) != 0
                )
            )
            {
                verdicts[k] = BatchVerdict.Rejected;
            }
        }
    }

    /// <summary>組の編集を文書ごとにまとめて適用した compilation と、各編集の member の範囲。範囲を対応付けられなければ不在</summary>
    private (
        CSharpCompilation Modified,
        Dictionary<SyntaxTree, SyntaxTree> Trees,
        TextSpan[] Spans
    )? Combine(Batched[] batch, CancellationToken cancellation)
    {
        var modified = ordinary;
        var trees = new Dictionary<SyntaxTree, SyntaxTree>();
        var spans = new TextSpan[batch.Length];
        foreach (
            var document in batch
                .Select((edit, k) => (Edit: edit, Position: k))
                .GroupBy(pair => pair.Edit.Original)
        )
        {
            var ordered = document.OrderBy(pair => pair.Edit.Change.Span.Start).ToArray();
            var text = document
                .Key.GetText(cancellation)
                .WithChanges(ordered.Select(pair => pair.Edit.Change));
            var shift = 0;
            foreach (var (edit, position) in ordered)
            {
                spans[position] = new TextSpan(edit.Member.Start + shift, edit.Member.Length);
                shift += edit.Change.NewText!.Length - edit.Change.Span.Length;
                if (
                    !text.ToString(spans[position])
                        .Equals(
                            edit.Edited.GetText(cancellation).ToString(edit.Member),
                            StringComparison.Ordinal
                        )
                )
                    return null;
            }

            var combined = document.Key.WithChangedText(text);
            trees[document.Key] = combined;
            modified = modified.ReplaceSyntaxTree(document.Key, combined);
        }

        return (modified, trees, spans);
    }

    /// <summary>member の範囲の compiler の診断による結論。抑止器で外し得る Error だけなら、文書単位の抑止の検査か一件ずつの検査に回す</summary>
    private BatchVerdict CompilerVerdict(
        SemanticModel model,
        TextSpan span,
        CancellationToken cancellation
    )
    {
        if (
            CompilerRejection(model.GetDiagnostics(span, cancellation), out var suppressibleFound)
            is not null
        )
            return BatchVerdict.Rejected;
        return suppressibleFound ? BatchVerdict.Undecided : BatchVerdict.Admitted;
    }

    /// <summary>member の範囲の analyzer の診断による結論。ビルドを失敗させる診断が範囲の外にあれば一件ずつの検査に回す</summary>
    private BatchVerdict AnalyzerVerdict(
        IEnumerable<Diagnostic> diagnostics,
        SyntaxTree tree,
        TextSpan span
    )
    {
        if (Volatile.Read(ref analyzerFailed) != 0)
            return BatchVerdict.Rejected;
        var verdict = BatchVerdict.Admitted;
        foreach (var diagnostic in diagnostics)
        {
            if (!IsFailure(diagnostic))
                continue;
            if (
                diagnostic.Location.SourceTree != tree
                || !span.Contains(diagnostic.Location.SourceSpan)
            )
                return BatchVerdict.Undecided;
            verdict = BatchVerdict.Rejected;
        }

        return verdict;
    }

    /// <summary>まとめて検査する編集</summary>
    /// <param name="Index">呼び出し側の編集の位置</param>
    /// <param name="Original">元の文書</param>
    /// <param name="Edited">一か所を置き換えた文書</param>
    /// <param name="Change">元の文書に対する置き換え</param>
    /// <param name="Member">編集を含む member の編集後の範囲。始まりは元の文書と同じ</param>
    /// <param name="Touched">全体検査の要る編集が診断を変え得る型。全体検査の要らない編集では不在</param>
    /// <param name="Suppressible">元の文書に抑止器で外し得る Error があり、文書単位の抑止の検査が要るか</param>
    /// <param name="Type">編集を含む最も外側の型の名前。型の範囲の検査が無ければ不在</param>
    private sealed record Batched(
        int Index,
        SyntaxTree Original,
        SyntaxTree Edited,
        TextChange Change,
        TextSpan Member,
        HashSet<string>? Touched,
        bool Suppressible,
        string? Type
    );
}
