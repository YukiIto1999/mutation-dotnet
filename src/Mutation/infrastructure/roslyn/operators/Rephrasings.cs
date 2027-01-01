using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>到達しないコードと空の block を残さずに変異と同じ振る舞いを書く編集の導出</summary>
/// <remarks>
/// 条件だけを定数にした編集や本体の先頭へ return を挿す編集では到達しないコードが残存
/// 警告を Error にする project では到達しないコードの警告により変異の中身と関係なく build が失敗
/// 振る舞いは同じなので演算子の編集が build で拒否されたときに代わりに使用
/// 残したコードの字面は元の文書から写したもの
/// 範囲にディレクティブがあれば編集の導出なし
/// </remarks>
internal static class Rephrasings
{
    /// <summary>
    /// 取り除いた跡に置く comment
    /// 空の block を咎める検査にとって中の comment は意図の表明
    /// </summary>
    private const string Removed = "/* removed */";

    /// <summary>取り除いた跡の block</summary>
    private const string Emptied = $"{{ {Removed} }}";

    /// <summary>条件を定数にした分岐か繰り返しで実行する側だけを残す編集</summary>
    /// <param name="owner">条件を持つ文か式</param>
    /// <param name="value">条件に置く定数</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>元の文書への編集(別の書き方が無ければ不在)</returns>
    internal static TextChange? ConstantCondition(
        SyntaxNode owner,
        bool value,
        SemanticModel model
    ) =>
        owner switch
        {
            IfStatementSyntax conditional => Keep(
                conditional,
                value ? conditional.Statement : conditional.Else?.Statement,
                model
            ),
            WhileStatementSyntax loop when !value => Keep(loop, null, model),
            ForStatementSyntax loop when !value && StartsWithoutEffect(loop, model) => Keep(
                loop,
                null,
                model
            ),
            _ => null,
        };

    /// <summary>文を取り除くと空になる block に取り除いた跡を残す編集</summary>
    /// <param name="statement">取り除く文</param>
    /// <returns>元の文書への編集(block に他の文が残れば不在)</returns>
    internal static TextChange? Omission(StatementSyntax statement) =>
        statement.Parent switch
        {
            BlockSyntax { Statements.Count: 1 } => new TextChange(statement.Span, Removed),
            BlockSyntax or SwitchSectionSyntax => null,
            _ => new TextChange(statement.Span, Emptied),
        };

    /// <summary>複数の文を持つ block から文を取り除いてその跡だけの block にする編集</summary>
    /// <param name="block">空にする block</param>
    /// <returns>元の文書への編集</returns>
    internal static TextChange? Emptying(BlockSyntax block) => new TextChange(block.Span, Emptied);

    /// <summary>member の本体を先頭で脱出する文だけにする編集</summary>
    /// <param name="body">member の本体</param>
    /// <param name="guard">本体の先頭で脱出する文</param>
    /// <param name="isAsync">await の無い本体を compiler が警告する member か</param>
    /// <returns>元の文書への編集(本体がディレクティブを含めば不在)</returns>
    internal static TextChange? GuardedBody(BlockSyntax body, StatementSyntax guard, bool isAsync)
    {
        if (HasDirective(body))
        {
            return null;
        }

        var exit = guard is ReturnStatementSyntax { Expression: null } ? "" : guard.ToString();
        var statements = isAsync
            ? $"await global::System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false); {exit}".TrimEnd()
            : exit;
        return new TextChange(body.Span, statements.Length == 0 ? Emptied : $"{{ {statements} }}");
    }

    /// <summary>文をその中の一つの文か取り除いた跡へ置き換えてそれで到達しなくなる後続の文も取り除く編集</summary>
    /// <param name="statement">置き換える文</param>
    /// <param name="kept">残す文(何も実行しなければ不在)</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>変える範囲の全体を覆う一つの編集(範囲にディレクティブかラベルがあれば不在)</returns>
    private static TextChange? Keep(
        StatementSyntax statement,
        StatementSyntax? kept,
        SemanticModel model
    )
    {
        if (HasDirective(statement))
        {
            return null;
        }

        var text = statement.SyntaxTree.GetText();
        var changes = new List<TextChange> { Place(statement, kept, text) };
        if (
            kept is not null
            && !Completes(kept, model)
            && !DropUnreachable(statement, changes, model)
        )
        {
            return null;
        }

        var covered = TextSpan.FromBounds(changes[0].Span.Start, changes[^1].Span.End);
        var changed = text.WithChanges(changes);
        return new TextChange(
            covered,
            changed.ToString(
                TextSpan.FromBounds(covered.Start, changed.Length - (text.Length - covered.End))
            )
        );
    }

    /// <summary>文の位置に残す文か取り除いた跡を置く編集</summary>
    /// <remarks>
    /// 文の列では残す block の中身を並べて入れ子の block を増やさない配置
    /// if の枝では block で囲んで後に続く else の相手を変えない配置
    /// </remarks>
    private static TextChange Place(
        StatementSyntax statement,
        StatementSyntax? kept,
        SourceText text
    ) =>
        (statement.Parent, kept) switch
        {
            (BlockSyntax or SwitchSectionSyntax, null) => new TextChange(statement.Span, Removed),
            (BlockSyntax or SwitchSectionSyntax, BlockSyntax block) when !Declares(block) =>
                new TextChange(
                    statement.Span,
                    block.Statements.Count == 0
                        ? Removed
                        : text.ToString(
                            TextSpan.FromBounds(
                                block.Statements[0].SpanStart,
                                block.Statements[^1].Span.End
                            )
                        )
                ),
            (ElseClauseSyntax { Parent: IfStatementSyntax outer } clause, null) => new TextChange(
                TextSpan.FromBounds(outer.Statement.Span.End, clause.Span.End),
                ""
            ),
            (_, null) => new TextChange(statement.Span, Emptied),
            (BlockSyntax or SwitchSectionSyntax or ElseClauseSyntax, _) or (_, BlockSyntax) =>
                new TextChange(statement.Span, text.ToString(kept.Span)),
            _ => new TextChange(statement.Span, $"{{ {text.ToString(kept.Span)} }}"),
        };

    /// <summary>
    /// 外へ出すと外側の名前の意味を変え得る名前を block が宣言するかの判定
    /// 式の中の変数の宣言も判定の対象
    /// </summary>
    private static bool Declares(BlockSyntax block) =>
        block.Statements.Any(static inner =>
            inner
                is LocalDeclarationStatementSyntax
                    or LocalFunctionStatementSyntax
                    or LabeledStatementSyntax
            || inner.DescendantNodes().Any(static node => node is SingleVariableDesignationSyntax)
        );

    /// <summary>終わりへ達しなくなった文の後続のうち到達しなくなる文を取り除く編集の追加</summary>
    /// <remarks>
    /// 外側の if が終わりへ達しなくなるのは反対側の枝も終わりへ達しないときだけ
    /// 残る文から呼ばれ得る local 関数の宣言は残す対象
    /// </remarks>
    /// <param name="statement">終わりへ達しなくなった文</param>
    /// <param name="changes">編集の追加先(並びは文書の順)</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>到達しなくなる文がディレクティブかラベルを含めば偽</returns>
    private static bool DropUnreachable(
        StatementSyntax statement,
        List<TextChange> changes,
        SemanticModel model
    )
    {
        SyntaxNode node = statement;
        while (true)
        {
            switch (node.Parent)
            {
                case BlockSyntax block when !Drop(block.Statements, (StatementSyntax)node, changes):
                case SwitchSectionSyntax section
                    when !Drop(section.Statements, (StatementSyntax)node, changes):
                    return false;
                case BlockSyntax or ElseClauseSyntax:
                    break;
                case IfStatementSyntax outer
                    when (node is ElseClauseSyntax ? outer.Statement : outer.Else?.Statement)
                        is { } other
                        && !Completes(other, model):
                    break;
                default:
                    return true;
            }

            node = node.Parent;
        }
    }

    /// <summary>文の列で終わりへ達しない文より後の文を取り除く編集の追加</summary>
    /// <returns>取り除く文がディレクティブかラベルを含めば偽</returns>
    private static bool Drop(
        SyntaxList<StatementSyntax> statements,
        StatementSyntax last,
        List<TextChange> changes
    )
    {
        var end = last.Span.End;
        for (var i = statements.IndexOf(last) + 1; i < statements.Count; i++)
        {
            var next = statements[i];
            if (next is LocalFunctionStatementSyntax local && Calls(statements, last, local))
            {
                end = next.Span.End;
                continue;
            }

            if (
                next.ContainsDirectives
                || next.DescendantNodesAndSelf().Any(static node => node is LabeledStatementSyntax)
            )
            {
                return false;
            }

            changes.Add(new TextChange(TextSpan.FromBounds(end, next.Span.End), ""));
            end = next.Span.End;
        }

        return true;
    }

    /// <summary>文の列の先頭から指定した文までが local 関数の名前を使うかの判定</summary>
    private static bool Calls(
        SyntaxList<StatementSyntax> statements,
        StatementSyntax last,
        LocalFunctionStatementSyntax local
    ) =>
        statements
            .TakeWhile(statement => statement.SpanStart <= last.SpanStart)
            .SelectMany(static statement => statement.DescendantNodes().OfType<SimpleNameSyntax>())
            .Any(name => name.Identifier.ValueText == local.Identifier.ValueText);

    /// <summary>文の実行がその終わりへ達し得るかの判定</summary>
    private static bool Completes(StatementSyntax statement, SemanticModel model) =>
        model.AnalyzeControlFlow(statement) is not { Succeeded: true, EndPointIsReachable: false };

    /// <summary>一度も回らない for の見出しに残すべき作用がないかの判定</summary>
    private static bool StartsWithoutEffect(ForStatementSyntax loop, SemanticModel model) =>
        loop.Initializers.Count == 0
        && (
            loop.Declaration?.Variables.All(variable =>
                variable.Initializer is null
                || model.GetConstantValue(variable.Initializer.Value).HasValue
                || model.GetSymbolInfo(variable.Initializer.Value).Symbol
                    is ILocalSymbol
                        or IParameterSymbol
                        or IFieldSymbol { IsStatic: false }
            )
            ?? true
        );

    /// <summary>node の範囲の内側にディレクティブがあるかの判定</summary>
    private static bool HasDirective(SyntaxNode node) =>
        node.ContainsDirectives
        && node.DescendantTrivia(node.Span).Any(static trivia => trivia.IsDirective);
}
