using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>member の中に閉じた複数の単体編集をまとめた検査</summary>
/// <remarks>
/// member ごとに一つずつ選んだ編集を一つの compilation に入れても各 member の範囲の診断は単独の編集と同じ
/// 理由は member の本体の束縛と member 範囲の analyzer が他の member の本体を読まないこと
/// 文書範囲の analyzer があるか元の文書に抑止器で外し得る Error があれば一つの組に一文書一編集
/// 一文書一編集とした文書の診断と抑止は単独の編集と同じ
/// 型の範囲の analyzer があれば一つの組に最も外側の型 (全ての partial 宣言を含む) 一つにつき一編集
/// その型の宣言の診断は単独の編集と同じ
/// 識別子を消す編集 (全体検査が要る編集) の全体検査は範囲の検査を通った後に置き換えの範囲が文書の中で重ならない編集を一つの組にまとめて実施
/// generator の出力は範囲と全体の検査で拒否しなかった編集だけを一件ずつ確かめる形
/// 拒否は生成の検査と範囲の検査の論理和なので順を入れ替えても結論は同じ
/// まとめた検査で範囲の外の診断か文書単位で抑止を確かめられない Error を見たらその編集は一件ずつの検査の対象
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>範囲の検査で一つの compilation にまとめる編集の数の上限</summary>
    private const int BatchLimit = 64;

    /// <summary>まとめた検査の結論</summary>
    private enum BatchVerdict
    {
        /// <summary>範囲の検査を通った状態</summary>
        Admitted,

        /// <summary>build を失敗させる診断が範囲に出る状態</summary>
        Rejected,

        /// <summary>まとめた検査では決められず一件ずつ検査する状態</summary>
        Undecided,
    }

    /// <summary>
    /// まとめられる編集の範囲の検査
    /// 拒否は記録し決められない編集は一件ずつの検査へ回す形
    /// </summary>
    /// <returns>範囲の検査を通り全体検査の要る編集</returns>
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

    /// <summary>まとめて検査してよい編集かどうかの判定(よければその記録)</summary>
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

    /// <summary>
    /// member か文書ごとに一つずつ編集を選び一つの組を上限の数までに分けた組の列
    /// 型の範囲の検査がある場合は最も外側の型ごとにも一つずつという選択条件
    /// </summary>
    /// <param name="batched">まとめて検査してよい編集</param>
    /// <param name="perDocument">
    /// 文書範囲の analyzer があり一つの組に一文書一編集とするかどうかを示す値
    /// 抑止器で外し得る Error を含む文書の編集は常に一文書一編集
    /// </param>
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

    /// <summary>組の編集を文書ごとにまとめて適用した compilation と各編集の member の範囲(範囲を対応付けられなければ不在)</summary>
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

    /// <summary>まとめて検査する編集</summary>
    /// <param name="Index">呼び出し側の編集の位置</param>
    /// <param name="Original">元の文書</param>
    /// <param name="Edited">一か所を置き換えた文書</param>
    /// <param name="Change">元の文書に対する置き換え</param>
    /// <param name="Member">編集を含む member の編集後の範囲(始まりは元の文書と同じ)</param>
    /// <param name="Touched">全体検査の要る編集が診断を変え得る型(全体検査の要らない編集では不在)</param>
    /// <param name="Suppressible">元の文書に抑止器で外し得る Error があり文書単位の抑止の検査が要るかどうかを示す値</param>
    /// <param name="Type">編集を含む最も外側の型の名前(型の範囲の検査が無ければ不在)</param>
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
