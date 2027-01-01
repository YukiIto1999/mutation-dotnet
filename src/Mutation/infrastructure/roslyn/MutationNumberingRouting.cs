using Microsoft.CodeAnalysis;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集のコンパイラ診断を踏まえた実行経路の選別</summary>
public static partial class MutationNumbering
{
    /// <summary>一文書の識別済みの候補</summary>
    /// <param name="Document">元の文書(候補がなければ不在)</param>
    /// <param name="Rows">
    /// 候補の識別
    /// schemata に注入可能な候補の後に構文の制約から単体ビルドする候補が並ぶ順序
    /// </param>
    /// <param name="Edited">
    /// 検査する候補ごとに単体編集を適用した構文木
    /// 元のバイト列を照合できないか検査しなければ不在
    /// </param>
    /// <param name="Fast">候補ごとの schemata で実行してよいか</param>
    private sealed record IdentifiedDocument(
        SourceDocument? Document,
        Identified[] Rows,
        SyntaxTree?[] Edited,
        bool[] Fast
    );

    /// <summary>検査する単体編集</summary>
    /// <param name="Document">候補の属する文書</param>
    /// <param name="Row">文書の中の候補の位置</param>
    /// <param name="Identified">この編集による候補の識別</param>
    /// <param name="Edited">編集を適用した構文木</param>
    private readonly record struct CheckedEdit(
        IdentifiedDocument Document,
        int Row,
        Identified Identified,
        SyntaxTree Edited
    )
    {
        /// <summary>同じ振る舞いの別の書き方の編集(無ければ不在)</summary>
        public CheckedEdit? Rephrased() =>
            SourceEdits.Rephrase(Identified.Candidate, out var edited) is { } patch
                ? this with
                {
                    Identified = Identify(Identified.Candidate, Document.Document!, patch),
                    Edited = edited!,
                }
                : null;
    }

    /// <summary>
    /// 全文書の候補の実行経路の選別
    /// 単体編集の検査はまとめられるものをまとめて実施
    /// 結果の順は候補の順を維持
    /// </summary>
    /// <remarks>
    /// 演算子の編集を build が拒否したら同じ振る舞いの別の書き方を候補の単体編集にして再検査
    /// 別の書き方も拒否されれば単体の source の検査が残骸の警告でなく変異の中身への拒否を報告できるよう別の書き方のまま引き渡し
    /// schemata の織り込みは書き方によらないので実行経路が変わっても観測するのは同じ振る舞い
    /// </remarks>
    /// <param name="gathered">文書ごとの schemata に注入可能な候補と構文の制約から単体ビルドする候補</param>
    /// <param name="admission">
    /// 対象 project のコンパイラと analyzer による実行経路の選別
    /// 開くのは検査が要るときに一度だけ
    /// </param>
    /// <param name="baseDirectory">文書を識別する相対パスの基点</param>
    /// <param name="cancellation">診断を中断する要求</param>
    /// <returns>文書ごとの実行経路別の候補と単体編集の鍵</returns>
    private static async Task<
        List<(SyntaxTree Tree, List<Identified> Candidates, List<Identified> Source)>
    > PartitionAsync(
        List<(
            SyntaxTree Tree,
            IReadOnlyList<MutationCandidate> Candidates,
            List<MutationCandidate> Source
        )> gathered,
        Func<SourceAdmission> admission,
        string baseDirectory,
        CancellationToken cancellation
    )
    {
        var documents = gathered
            .Select(entry =>
                IdentifyDocument(entry.Candidates, entry.Source, entry.Tree, baseDirectory)
            )
            .ToArray();
        var edits = documents
            .SelectMany(document =>
                document.Edited.Select(
                    (edited, row) => (Document: document, Row: row, Edited: edited)
                )
            )
            .Where(edit => edit.Edited is not null)
            .Select(edit => new CheckedEdit(
                edit.Document,
                edit.Row,
                edit.Document.Rows[edit.Row],
                edit.Edited!
            ))
            .ToArray();
        if (edits.Length > 0)
        {
            var checker = admission();
            var rephrased = (await SettleAsync(checker, edits, cancellation).ConfigureAwait(false))
                .Select(edit => edit.Rephrased())
                .OfType<CheckedEdit>()
                .ToArray();
            foreach (var edit in rephrased)
            {
                edit.Document.Rows[edit.Row] = edit.Identified;
            }
            if (rephrased.Length > 0)
            {
                await SettleAsync(checker, rephrased, cancellation).ConfigureAwait(false);
            }
        }

        return gathered
            .Select((entry, d) => Route(entry.Tree, entry.Candidates, documents[d]))
            .ToList();
    }

    /// <summary>単体編集の検査と build が拒否しない編集を持つ候補の実行経路の記録</summary>
    /// <returns>build が拒否する編集の列</returns>
    private static async Task<List<CheckedEdit>> SettleAsync(
        SourceAdmission admission,
        CheckedEdit[] edits,
        CancellationToken cancellation
    )
    {
        var routes = await admission
            .RouteAsync(
                edits.Select(edit => (edit.Document.Document!.Tree, edit.Edited)).ToArray(),
                cancellation
            )
            .ConfigureAwait(false);
        var rejected = new List<CheckedEdit>();
        for (var i = 0; i < edits.Length; i++)
        {
            var edit = edits[i];
            if (routes[i] == SourceRoute.Rejected)
            {
                rejected.Add(edit);
                continue;
            }

            edit.Document.Fast[edit.Row] = routes[i] == SourceRoute.Schemata;
        }

        return rejected;
    }

    /// <summary>一文書の候補の識別</summary>
    /// <param name="candidates">schemata に注入可能な候補</param>
    /// <param name="source">構文の制約から単体ビルドする候補(検査対象は別の書き方を持つものだけ)</param>
    /// <param name="tree">元の文書</param>
    /// <param name="baseDirectory">文書を識別する相対パスの基点</param>
    /// <returns>候補の順の識別と単体編集</returns>
    private static IdentifiedDocument IdentifyDocument(
        IReadOnlyList<MutationCandidate> candidates,
        List<MutationCandidate> source,
        SyntaxTree tree,
        string baseDirectory
    )
    {
        var count = candidates.Count + source.Count;
        var identified = new IdentifiedDocument(
            count == 0 ? null : SourceDocument.Read(tree, baseDirectory),
            new Identified[count],
            new SyntaxTree?[count],
            new bool[count]
        );
        for (var row = 0; row < count; row++)
        {
            var candidate =
                row < candidates.Count
                    ? candidates[row].Origin ?? candidates[row]
                    : source[row - candidates.Count];
            var patch = SourceEdits.Render(candidate, out var edited)
                is SourceRendering.Rendered rendered
                ? rendered.Patch
                : null;
            identified.Rows[row] = Identify(candidate, identified.Document!, patch);
            identified.Edited[row] =
                row < candidates.Count
                || (candidate.Rephrase is not null && identified.Rows[row].Key is not null)
                    ? edited
                    : null;
        }

        return identified;
    }

    /// <summary>
    /// 検査の結果による一文書の振り分け
    /// 検査を通らなかった候補は単体ビルドの候補の後に候補の順で配置
    /// </summary>
    /// <param name="tree">元の文書</param>
    /// <param name="candidates">schemata に注入可能な候補</param>
    /// <param name="document">候補の識別と検査の結果</param>
    /// <returns>実行経路ごとの候補と単体編集の鍵</returns>
    private static (SyntaxTree Tree, List<Identified> Candidates, List<Identified> Source) Route(
        SyntaxTree tree,
        IReadOnlyList<MutationCandidate> candidates,
        IdentifiedDocument document
    )
    {
        var fastRows = new List<Identified>(candidates.Count);
        var sourceRows = new List<Identified>(document.Rows[candidates.Count..]);
        for (var row = 0; row < candidates.Count; row++)
        {
            if (document.Fast[row])
                fastRows.Add(document.Rows[row] with { Candidate = candidates[row] });
            else
                sourceRows.Add(document.Rows[row]);
        }

        return (tree, fastRows, sourceRows);
    }
}
