using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>member の中に閉じた複数の単体編集をまとめた検査</summary>
/// <remarks>
/// member の本体の束縛と member 範囲の analyzer は他の member の本体を読まないので、member ごとに一つずつ選んだ編集を一つの compilation に入れても、各 member の範囲の診断は単独の編集と同じになる
/// 文書範囲の analyzer があれば一つの組に一文書一編集とし、その文書の診断は単独の編集と同じになる
/// 識別子を消す編集 (全体検査が要る編集) は、source の型と member への参照を増やさないものだけを別の組にまとめる。組の中のどの編集も参照を減らすだけなので、
/// 単独の編集で出る未使用の宣言の診断はまとめた compilation でも出る。全体の診断は、編集の属する型と参照を減らした宣言の属する型で編集へ帰属させ、帰属した編集と帰属できない診断の組は一件ずつの検査に回す
/// generator と抑止器の要る編集はまとめない。まとめた検査で範囲の外の診断か抑止器で外し得る Error を見たら、その編集は一件ずつの検査に回す
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>一つの compilation にまとめる編集の数の上限</summary>
    private const int BatchLimit = 64;

    /// <summary>まとめた検査の結論</summary>
    private enum BatchVerdict
    {
        /// <summary>schemata で実行してよい</summary>
        Admitted,

        /// <summary>SDK ビルドへ回す</summary>
        Rejected,

        /// <summary>まとめた検査では決められず、一件ずつ検査する</summary>
        Undecided,
    }

    /// <summary>複数の単体編集それぞれを SDK ビルドへ回すべきか</summary>
    /// <remarks>generator の出力は編集ごとに確かめ、まとめられる編集をまとめて検査し、残りを一件ずつ並行に検査する。元版が SDK と一致しなければ全て回す</remarks>
    /// <param name="edits">元の文書と、一か所を置き換えた文書の組</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>編集ごとの、SDK ビルドへ回すなら真</returns>
    internal async Task<bool[]> RequireSourceAsync(IReadOnlyList<(SyntaxTree Original, SyntaxTree Edited)> edits, CancellationToken cancellation)
    {
        var requires = new bool[edits.Count];
        if (Failed)
        {
            Array.Fill(requires, true);
            return requires;
        }

        var (reached, baseline) = Start(cancellation);
        var scopes = await reached.ConfigureAwait(false);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = cancellation };
        var candidates = new Batched?[edits.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, edits.Count), parallel, (i, token) =>
        {
            if (generatorInputs?.RequiresSource(edits[i].Original, edits[i].Edited, token) == true) requires[i] = true;
            else candidates[i] = Batchable(i, edits[i].Original, edits[i].Edited, scopes, token);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var single = new ConcurrentQueue<int>(Enumerable.Range(0, edits.Count).Where(i => !requires[i] && candidates[i] is null));
        await Parallel.ForEachAsync(Batches(candidates.OfType<Batched>(), !scopes.Document.IsEmpty), parallel, async (batch, token) =>
        {
            var verdicts = await CheckBatchAsync(batch, scopes, token).ConfigureAwait(false);
            for (var k = 0; k < batch.Length; k++)
            {
                if (verdicts[k] == BatchVerdict.Undecided) single.Enqueue(batch[k].Index);
                else requires[batch[k].Index] = verdicts[k] == BatchVerdict.Rejected;
            }
        }).ConfigureAwait(false);
        await Parallel.ForEachAsync(single, parallel, async (i, token) =>
            requires[i] = await RejectionAsync(edits[i].Original, edits[i].Edited, scopes, token).ConfigureAwait(false) is not null).ConfigureAwait(false);
        if (await baseline.ConfigureAwait(false) || Failed)
        {
            Array.Fill(requires, true);
        }

        return requires;
    }

    /// <summary>まとめて検査してよい編集か。よければその記録</summary>
    private Batched? Batchable(int index, SyntaxTree original, SyntaxTree edited, AdmissionReach reach, CancellationToken cancellation)
    {
        var scope = EditScope.Of(original, edited, cancellation);
        if (scope is not { Member: { } member, Change: { } change } || HasSuppressible(original, cancellation)) return null;
        if (!scope.RemovesReferences || (!reach.CompilerWide && reach.Whole.IsEmpty)) return new Batched(index, original, edited, change, member, null);
        return Touched(original, edited, member, change, cancellation) is { } touched ? new Batched(index, original, edited, change, member, touched) : null;
    }

    /// <summary>member か文書ごとに一つずつ編集を選んだ組の列。全体検査の要る編集は別の組にし、一つの組は上限の数までに分ける</summary>
    /// <param name="batched">まとめて検査してよい編集</param>
    /// <param name="perDocument">文書範囲の analyzer があり、一つの組に一文書一編集とするか</param>
    private static IEnumerable<Batched[]> Batches(IEnumerable<Batched> batched, bool perDocument) =>
        batched.GroupBy(edit => edit.Touched is null).SelectMany(stream => Rounds(stream, perDocument));

    /// <summary>同じ鍵の編集を同じ組に入れない組の列</summary>
    private static IEnumerable<Batched[]> Rounds(IEnumerable<Batched> batched, bool perDocument)
    {
        var queues = batched.GroupBy(edit => (edit.Original, perDocument ? 0 : edit.Member.Start)).Select(group => new Queue<Batched>(group)).ToList();
        while (queues.Count > 0)
        {
            var round = queues.Select(queue => queue.Dequeue()).ToArray();
            queues.RemoveAll(queue => queue.Count == 0);
            foreach (var chunk in round.Chunk(BatchLimit))
            {
                yield return chunk;
            }
        }
    }

    /// <summary>一つの組の編集を全て入れた compilation での、各 member の範囲の検査</summary>
    private async Task<BatchVerdict[]> CheckBatchAsync(Batched[] batch, AdmissionReach reach, CancellationToken cancellation)
    {
        var verdicts = new BatchVerdict[batch.Length];
        if (Combine(batch, cancellation) is not var (modified, trees, spans))
        {
            Array.Fill(verdicts, BatchVerdict.Undecided);
            return verdicts;
        }

        var models = trees.ToDictionary(pair => pair.Key, pair => modified.GetSemanticModel(pair.Value));
        for (var k = 0; k < batch.Length; k++)
        {
            verdicts[k] = CompilerVerdict(models[batch[k].Original], spans[k], cancellation);
        }

        if (!reach.Member.IsEmpty)
        {
            var analysis = modified.WithAnalyzers(reach.Member, options!);
            for (var k = 0; k < batch.Length; k++)
            {
                if (verdicts[k] != BatchVerdict.Admitted) continue;
                var model = models[batch[k].Original];
                var result = await analysis.GetAnalysisResultAsync(model, spans[k], cancellation).ConfigureAwait(false);
                verdicts[k] = AnalyzerVerdict(result.GetAllDiagnostics(), model.SyntaxTree, spans[k]);
            }
        }

        if (!reach.Document.IsEmpty)
        {
            await DocumentVerdictsAsync(modified, trees, batch, verdicts, reach, cancellation).ConfigureAwait(false);
        }

        if (batch[0].Touched is not null)
        {
            await WideVerdictsAsync(batch, verdicts, reach, cancellation).ConfigureAwait(false);
        }

        return verdicts;
    }

    /// <summary>一文書一編集の組での、文書範囲の analyzer の検査。文書の診断は単独の編集と同じなので Error はその編集の拒否</summary>
    private async Task DocumentVerdictsAsync(CSharpCompilation modified, Dictionary<SyntaxTree, SyntaxTree> trees, Batched[] batch, BatchVerdict[] verdicts,
        AdmissionReach reach, CancellationToken cancellation)
    {
        var syntax = modified.WithAnalyzers(reach.Document, options!);
        var documented = modified;
        var analyzable = new Dictionary<SyntaxTree, SyntaxTree>();
        foreach (var tree in trees.Values)
        {
            (documented, analyzable[tree]) = CompilerSuppression.Analyzable(documented, tree, cancellation);
        }

        var semantic = documented.WithAnalyzers(reach.Document, options!);
        for (var k = 0; k < batch.Length; k++)
        {
            if (verdicts[k] != BatchVerdict.Admitted) continue;
            var tree = trees[batch[k].Original];
            if (Rejects((await syntax.GetAnalysisResultAsync(tree, cancellation).ConfigureAwait(false)).GetAllDiagnostics())
                || Rejects((await semantic.GetAnalysisResultAsync(documented.GetSemanticModel(analyzable[tree]), null, cancellation).ConfigureAwait(false)).GetAllDiagnostics()))
            {
                verdicts[k] = BatchVerdict.Rejected;
            }
        }
    }

    /// <summary>組の編集を文書ごとにまとめて適用した compilation と、各編集の member の範囲。範囲を対応付けられなければ不在</summary>
    private (CSharpCompilation Modified, Dictionary<SyntaxTree, SyntaxTree> Trees, TextSpan[] Spans)? Combine(Batched[] batch, CancellationToken cancellation)
    {
        var modified = ordinary;
        var trees = new Dictionary<SyntaxTree, SyntaxTree>();
        var spans = new TextSpan[batch.Length];
        foreach (var document in batch.Select((edit, k) => (Edit: edit, Position: k)).GroupBy(pair => pair.Edit.Original))
        {
            var ordered = document.OrderBy(pair => pair.Edit.Change.Span.Start).ToArray();
            var text = document.Key.GetText(cancellation).WithChanges(ordered.Select(pair => pair.Edit.Change));
            var shift = 0;
            foreach (var (edit, position) in ordered)
            {
                spans[position] = new TextSpan(edit.Member.Start + shift, edit.Member.Length);
                shift += (edit.Change.NewText?.Length ?? 0) - edit.Change.Span.Length;
                if (!text.ToString(spans[position]).Equals(edit.Edited.GetText(cancellation).ToString(edit.Member), StringComparison.Ordinal)) return null;
            }

            var combined = document.Key.WithChangedText(text);
            trees[document.Key] = combined;
            modified = modified.ReplaceSyntaxTree(document.Key, combined);
        }

        return (modified, trees, spans);
    }

    /// <summary>member の範囲の compiler の診断による結論。抑止器で外し得る Error だけなら一件ずつの検査に回す</summary>
    private BatchVerdict CompilerVerdict(SemanticModel model, TextSpan span, CancellationToken cancellation)
    {
        var verdict = BatchVerdict.Admitted;
        foreach (var diagnostic in model.GetDiagnostics(span, cancellation))
        {
            if (diagnostic.IsSuppressed || diagnostic.Severity != DiagnosticSeverity.Error) continue;
            if (diagnostic.DefaultSeverity == DiagnosticSeverity.Error || !CanSuppress(diagnostic.Id)) return BatchVerdict.Rejected;
            verdict = BatchVerdict.Undecided;
        }

        return verdict;
    }

    /// <summary>member の範囲の analyzer の診断による結論。ビルドを失敗させる診断が範囲の外にあれば一件ずつの検査に回す</summary>
    private BatchVerdict AnalyzerVerdict(IEnumerable<Diagnostic> diagnostics, SyntaxTree tree, TextSpan span)
    {
        if (Volatile.Read(ref analyzerFailed) != 0) return BatchVerdict.Rejected;
        var failing = diagnostics.Where(d => !d.IsSuppressed && (d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "AD0002")).ToArray();
        if (failing.Length == 0) return BatchVerdict.Admitted;
        return failing.All(d => d.Location.SourceTree == tree && span.Contains(d.Location.SourceSpan)) ? BatchVerdict.Rejected : BatchVerdict.Undecided;
    }

    /// <summary>まとめて検査する編集</summary>
    /// <param name="Index">呼び出し側の編集の位置</param>
    /// <param name="Original">元の文書</param>
    /// <param name="Edited">一か所を置き換えた文書</param>
    /// <param name="Change">元の文書に対する置き換え</param>
    /// <param name="Member">編集を含む member の編集後の範囲。始まりは元の文書と同じ</param>
    /// <param name="Touched">全体検査の要る編集が診断を変え得る型。全体検査の要らない編集では不在</param>
    private sealed record Batched(int Index, SyntaxTree Original, SyntaxTree Edited, TextChange Change, TextSpan Member, HashSet<string>? Touched);
}
