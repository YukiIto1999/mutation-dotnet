using Microsoft.CodeAnalysis;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集のコンパイラ診断を踏まえた実行経路の選別</summary>
public static partial class MutationNumbering
{
    /// <summary>一文書の識別済みの候補</summary>
    /// <param name="Candidates">schemata に注入可能な候補の識別。候補の順</param>
    /// <param name="Edited">候補ごとの単体編集を適用した構文木。元のバイト列を照合できなければ不在</param>
    /// <param name="Source">構文の制約から単体ビルドする候補の識別</param>
    private sealed record IdentifiedDocument(Identified[] Candidates, SyntaxTree?[] Edited, List<Identified> Source);

    /// <summary>全文書の候補の実行経路の選別。単体編集の検査はまとめられるものをまとめ、結果の順は候補の順に保つ</summary>
    /// <param name="gathered">文書ごとの schemata に注入可能な候補と、構文の制約から単体ビルドする候補</param>
    /// <param name="admission">対象 project のコンパイラと analyzer による実行経路の選別。検査が要るときに一度だけ開く</param>
    /// <param name="baseDirectory">文書を識別する相対パスの基点</param>
    /// <param name="cancellation">診断を中断する要求</param>
    /// <returns>文書ごとの実行経路別の候補と単体編集の鍵</returns>
    private static async Task<List<(SyntaxTree Tree, List<Identified> Candidates, List<Identified> Source)>> PartitionAsync(
        List<(SyntaxTree Tree, IReadOnlyList<MutationCandidate> Candidates, List<MutationCandidate> Source)> gathered,
        Func<SourceAdmission> admission,
        string baseDirectory,
        CancellationToken cancellation)
    {
        var documents = gathered.Select(entry => IdentifyDocument(entry.Candidates, entry.Source, entry.Tree, baseDirectory)).ToArray();
        var fast = documents.Select(document => new bool[document.Candidates.Length]).ToArray();
        var edits = documents
            .SelectMany((document, d) => document.Edited.Select((edited, c) => (Document: d, Candidate: c, Edited: edited)))
            .Where(edit => edit.Edited is not null)
            .ToList();
        if (edits.Count > 0)
        {
            var requires = await admission().RequireSourceAsync(edits.Select(edit => (gathered[edit.Document].Tree, edit.Edited!)).ToArray(), cancellation)
                .ConfigureAwait(false);
            for (var i = 0; i < edits.Count; i++)
            {
                fast[edits[i].Document][edits[i].Candidate] = !requires[i];
            }
        }

        return gathered.Select((entry, d) => Route(entry.Tree, entry.Candidates, documents[d], fast[d])).ToList();
    }

    /// <summary>一文書の候補の識別</summary>
    /// <param name="candidates">schemata に注入可能な候補</param>
    /// <param name="source">構文の制約から単体ビルドする候補</param>
    /// <param name="tree">元の文書</param>
    /// <param name="baseDirectory">文書を識別する相対パスの基点</param>
    /// <returns>候補の順の識別と単体編集</returns>
    private static IdentifiedDocument IdentifyDocument(IReadOnlyList<MutationCandidate> candidates, List<MutationCandidate> source, SyntaxTree tree, string baseDirectory)
    {
        var identified = new Identified[candidates.Count];
        var edited = new SyntaxTree?[candidates.Count];
        if (candidates.Count + source.Count == 0) return new(identified, edited, []);
        var document = SourceDocument.Read(tree, baseDirectory);
        var sourceRows = source.Select(candidate => Identify(candidate, document, out _)).ToList();
        for (var c = 0; c < candidates.Count; c++)
        {
            identified[c] = Identify(candidates[c].Origin ?? candidates[c], document, out edited[c]);
        }
        return new(identified, edited, sourceRows);
    }

    /// <summary>検査の結果による一文書の振り分け。検査を通らなかった候補は単体ビルドの候補の後に候補の順で並ぶ</summary>
    /// <param name="tree">元の文書</param>
    /// <param name="candidates">schemata に注入可能な候補</param>
    /// <param name="document">候補の識別</param>
    /// <param name="fast">候補ごとの schemata で実行してよいか</param>
    /// <returns>実行経路ごとの候補と単体編集の鍵</returns>
    private static (SyntaxTree Tree, List<Identified> Candidates, List<Identified> Source) Route(
        SyntaxTree tree, IReadOnlyList<MutationCandidate> candidates, IdentifiedDocument document, bool[] fast)
    {
        var fastRows = new List<Identified>(candidates.Count);
        for (var c = 0; c < candidates.Count; c++)
        {
            if (fast[c]) fastRows.Add(document.Candidates[c] with { Candidate = candidates[c] });
            else document.Source.Add(document.Candidates[c]);
        }
        return (tree, fastRows, document.Source);
    }
}
