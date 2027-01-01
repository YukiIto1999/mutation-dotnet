using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>ジャンプ文を除いた後に制御が進む先を字句と一定値の条件から求める解析</summary>
internal static class JumpContinuation
{
    /// <summary>ジャンプを除いた後にジャンプ先と異なる継続へ進むかの判定</summary>
    /// <remarks>
    /// 構造上そのままジャンプ先へ抜ける末尾のジャンプは等価として除外
    /// 同じ脱出が続くジャンプも等価として除外
    /// </remarks>
    /// <param name="statement">除去対象の値なしの return 文・continue 文・yield break 文</param>
    /// <param name="model">一定値の条件を判定する意味解析</param>
    /// <returns>次に実行する文かループの繰り返しを確認できる場合に真</returns>
    internal static bool HasContinuation(StatementSyntax statement, SemanticModel model)
    {
        var target = JumpTarget(statement);
        for (
            SyntaxNode child = statement;
            child.Parent is { } parent && parent != target;
            child = parent
        )
        {
            if (
                child is StatementSyntax current
                && NextStatement(parent, current, model) is { } next
            )
            {
                return next
                        is not (
                            BreakStatementSyntax
                            or ContinueStatementSyntax
                            or GotoStatementSyntax
                        )
                    && next.RawKind != statement.RawKind;
            }

            if (
                parent is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax
                || (
                    parent is DoStatementSyntax loop
                    && model.GetConstantValue(loop.Condition)
                        is not { HasValue: true, Value: false }
                )
            )
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>ジャンプが制御を移す先の構文 node</summary>
    /// <param name="statement">除去対象のジャンプ文</param>
    /// <returns>
    /// continue なら最も内側のループ
    /// それ以外なら最も内側の関数本体の持ち主か最上位ステートメントの文書
    /// </returns>
    private static SyntaxNode? JumpTarget(StatementSyntax statement) =>
        statement is ContinueStatementSyntax
            ? statement
                .Ancestors()
                .FirstOrDefault(static node =>
                    node
                        is ForStatementSyntax
                            or CommonForEachStatementSyntax
                            or WhileStatementSyntax
                            or DoStatementSyntax
                )
            : statement
                .Ancestors()
                .FirstOrDefault(static node =>
                    node
                        is BaseMethodDeclarationSyntax
                            or AccessorDeclarationSyntax
                            or LocalFunctionStatementSyntax
                            or AnonymousFunctionExpressionSyntax
                            or CompilationUnitSyntax
                );

    /// <summary>同じ文の列で後に続く文のうち実行し得る最初の文</summary>
    /// <param name="parent">文の列を持つ block・switch の節・最上位ステートメント</param>
    /// <param name="current">列の中の現在の文</param>
    /// <param name="model">条件分岐の一定値を判定する意味解析</param>
    /// <returns>実行し得る後続の文があればその文</returns>
    private static StatementSyntax? NextStatement(
        SyntaxNode parent,
        StatementSyntax current,
        SemanticModel model
    ) =>
        parent switch
        {
            BlockSyntax block => NextExecutableStatement(
                block.Statements,
                block.Statements.IndexOf(current) + 1,
                model
            ),
            SwitchSectionSyntax section => NextExecutableStatement(
                section.Statements,
                section.Statements.IndexOf(current) + 1,
                model
            ),
            GlobalStatementSyntax { Parent: CompilationUnitSyntax unit } global => unit
                .Members.SkipWhile(member => member != global)
                .Skip(1)
                .OfType<GlobalStatementSyntax>()
                .Select(next => FirstExecutableStatement(next.Statement, model))
                .FirstOrDefault(next => next is not null),
            _ => null,
        };

    /// <summary>作用のない文を飛ばした後の字句上の継続先</summary>
    /// <param name="statements">継続先を探す文の列</param>
    /// <param name="start">探索開始位置</param>
    /// <param name="model">条件分岐の一定値を判定する意味解析</param>
    /// <returns>実行し得る最初の文があればその文</returns>
    private static StatementSyntax? NextExecutableStatement(
        SyntaxList<StatementSyntax> statements,
        int start,
        SemanticModel model
    )
    {
        for (var index = start; index < statements.Count; index++)
        {
            if (FirstExecutableStatement(statements[index], model) is { } next)
            {
                return next;
            }
        }
        return null;
    }

    /// <summary>実行が確定した内側の文へ展開した場合の最初の作用</summary>
    /// <param name="statement">継続先になる可能性のある文</param>
    /// <param name="model">条件分岐の一定値を判定する意味解析</param>
    /// <returns>実行し得る文がなければ不在</returns>
    private static StatementSyntax? FirstExecutableStatement(
        StatementSyntax? statement,
        SemanticModel model
    ) =>
        statement switch
        {
            null or EmptyStatementSyntax or LocalFunctionStatementSyntax => null,
            BlockSyntax block => NextExecutableStatement(block.Statements, 0, model),
            IfStatementSyntax conditional
                when model.GetConstantValue(conditional.Condition)
                    is { HasValue: true, Value: bool condition } => FirstExecutableStatement(
                condition ? conditional.Statement : conditional.Else?.Statement,
                model
            ),
            _ => statement,
        };
}
