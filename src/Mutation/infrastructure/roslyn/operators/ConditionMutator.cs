using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>分岐と繰り返しの条件式を定数か否定へ置き換える変異の生成</summary>
public sealed class ConditionMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        var (owner, condition, allowTrue) = node switch
        {
            IfStatementSyntax ifStatement => ((SyntaxNode)ifStatement, ifStatement.Condition, true),
            ConditionalExpressionSyntax ternary => ((SyntaxNode)ternary, ternary.Condition, true),
            WhileStatementSyntax whileStatement => (
                (SyntaxNode)whileStatement,
                whileStatement.Condition,
                false
            ),
            DoStatementSyntax doStatement => (
                (SyntaxNode)doStatement,
                doStatement.Condition,
                false
            ),
            ForStatementSyntax forStatement => (
                (SyntaxNode)forStatement,
                forStatement.Condition,
                false
            ),
            _ => ((SyntaxNode?)null, null, false),
        };
        if (condition is null || !IsMutableCondition(condition, model))
        {
            yield break;
        }

        var inStatic = MutationContexts.IsStaticContext(condition);
        if (DeclaresVariables(condition))
        {
            if (
                owner is not StatementSyntax statement
                || DeclaredVariableIsReadOutsideCondition(statement, condition)
            )
            {
                yield break;
            }

            yield return NegationCandidate(statement, condition, inStatic);
            yield break;
        }

        if (allowTrue)
        {
            yield return LiteralCandidate(owner!, condition, true, model, inStatic);
        }

        yield return LiteralCandidate(owner!, condition, false, model, inStatic);
    }

    /// <summary>条件式を true / false リテラルへ置き換える候補の生成</summary>
    private static MutationCandidate.ExpressionSwap LiteralCandidate(
        SyntaxNode owner,
        ExpressionSyntax condition,
        bool value,
        SemanticModel model,
        bool inStatic
    )
    {
        var replacement = SyntaxFactory.LiteralExpression(
            value ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression
        );
        return new MutationCandidate.ExpressionSwap(
            condition,
            _ => replacement,
            nameof(ConditionMutator),
            replacement.ToString(),
            inStatic
        )
        {
            Rephrase = () => Rephrasings.ConstantCondition(owner, value, model),
        };
    }

    /// <summary>変数を宣言する条件式を否定へ置き換える候補の生成</summary>
    private static MutationCandidate NegationCandidate(
        StatementSyntax statement,
        ExpressionSyntax condition,
        bool inStatic
    )
    {
        var replacement = Negate(condition);
        if (ContainsOutDeclaration(condition))
        {
            return new MutationCandidate.ExpressionSwap(
                condition,
                visited => Negate(visited),
                nameof(ConditionMutator),
                replacement.NormalizeWhitespace().ToString(),
                inStatic
            )
            {
                AllowsExpressionHazard = true,
                UsesInlineBooleanToggle = true,
            };
        }

        return new MutationCandidate.StatementSwap(
            statement,
            visited => NegateStatement(visited),
            nameof(ConditionMutator),
            replacement.NormalizeWhitespace().ToString(),
            inStatic
        )
        {
            ReportTarget = condition,
        };
    }

    /// <summary>条件を否定した statement の再構築</summary>
    private static StatementSyntax NegateStatement(StatementSyntax statement) =>
        statement switch
        {
            IfStatementSyntax ifStatement => ifStatement.WithCondition(
                Negate(ifStatement.Condition)
            ),
            WhileStatementSyntax whileStatement => whileStatement.WithCondition(
                Negate(whileStatement.Condition)
            ),
            DoStatementSyntax doStatement => doStatement.WithCondition(
                Negate(doStatement.Condition)
            ),
            ForStatementSyntax forStatement => forStatement.WithCondition(
                forStatement.Condition is { } condition ? Negate(condition) : null
            ),
            _ => statement,
        };

    /// <summary>条件変数が条件の外で読まれるかの判定</summary>
    private static bool DeclaredVariableIsReadOutsideCondition(
        StatementSyntax statement,
        ExpressionSyntax condition
    )
    {
        var conditionNodes = condition.DescendantNodesAndSelf().ToHashSet();
        var patternVariableNames = condition
            .DescendantNodes()
            .OfType<SingleVariableDesignationSyntax>()
            .Where(designation =>
                designation.Ancestors().Any(ancestor => ancestor is PatternSyntax)
            )
            .Select(designation => designation.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        if (
            statement
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(identifier => !conditionNodes.Contains(identifier))
                .Any(identifier => patternVariableNames.Contains(identifier.Identifier.ValueText))
        )
        {
            return true;
        }

        if (statement.Parent is not BlockSyntax block)
        {
            return false;
        }

        var statementIndex = block.Statements.IndexOf(statement);
        return block
            .Statements.Skip(statementIndex + 1)
            .SelectMany(sibling => sibling.DescendantNodes().OfType<IdentifierNameSyntax>())
            .Any(identifier => patternVariableNames.Contains(identifier.Identifier.ValueText));
    }

    /// <summary>条件式を括弧付きの論理否定へ再構築</summary>
    private static PrefixUnaryExpressionSyntax Negate(ExpressionSyntax condition) =>
        SyntaxFactory.PrefixUnaryExpression(
            SyntaxKind.LogicalNotExpression,
            SyntaxFactory.ParenthesizedExpression(condition)
        );

    /// <summary>
    /// 置き換えてよい条件式かの判定
    /// リテラルと定数と bool 以外の除外
    /// </summary>
    private static bool IsMutableCondition(ExpressionSyntax condition, SemanticModel model)
    {
        if (
            condition.Kind()
            is SyntaxKind.TrueLiteralExpression
                or SyntaxKind.FalseLiteralExpression
        )
        {
            return false;
        }

        return model.GetTypeInfo(condition).ConvertedType?.SpecialType
            == SpecialType.System_Boolean;
    }

    /// <summary>out 引数か pattern 変数を宣言する条件かの判定</summary>
    private static bool DeclaresVariables(ExpressionSyntax condition) =>
        condition.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any()
        || ContainsOutDeclaration(condition);

    /// <summary>out 引数の宣言を含む条件かの判定</summary>
    private static bool ContainsOutDeclaration(ExpressionSyntax condition) =>
        condition
            .DescendantNodes()
            .OfType<ArgumentSyntax>()
            .Any(argument => argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword));
}
