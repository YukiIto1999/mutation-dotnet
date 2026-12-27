using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>新規オブジェクトへの同名メンバーの転記漏れを検査する演算子</summary>
public sealed class CopyOmissionMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node
            is BaseObjectCreationExpressionSyntax
            {
                Initializer:
                {
                    RawKind: (int)SyntaxKind.ObjectInitializerExpression,
                    Expressions.Count: >= 2,
                    ContainsDirectives: false
                } initializer
            } creation
        && model.GetOperation(creation) is IObjectCreationOperation
            ? Omissions(creation, initializer, model)
            : [];

    /// <summary>同じ変数から異なるメンバーを転記する箇所ごとの単体変異</summary>
    /// <param name="creation">書き換えるオブジェクト生成式</param>
    /// <param name="initializer">転記先の初期化子</param>
    /// <param name="model">転記元の変数を識別する意味解析</param>
    /// <returns>必須メンバーを残す省略候補の列</returns>
    private static IEnumerable<MutationCandidate> Omissions(
        BaseObjectCreationExpressionSyntax creation,
        InitializerExpressionSyntax initializer,
        SemanticModel model
    )
    {
        var inStaticContext = MutationContexts.IsStaticContext(creation);
        var sourceOnly =
            creation is ImplicitObjectCreationExpressionSyntax
            && creation.Parent
                is not ArrowExpressionClauseSyntax
                {
                    Parent: MethodDeclarationSyntax
                        or LocalFunctionStatementSyntax
                        or PropertyDeclarationSyntax
                }
                ? "target-typed-construction"
                : null;
        var groups = InitializerCopies
            .Copies(initializer, model)
            .GroupBy(copy => copy.Receiver, SymbolEqualityComparer.Default);
        foreach (var group in groups)
        {
            var first = group.First().Destination;
            if (!group.Any(copy => !SymbolEqualityComparer.Default.Equals(copy.Destination, first)))
            {
                continue;
            }

            foreach (var (index, _, destination) in group)
            {
                if (
                    destination
                        is not (
                            IPropertySymbol { IsRequired: true }
                            or IFieldSymbol { IsRequired: true }
                        )
                    && CanRemove(initializer.Expressions, index)
                )
                {
                    yield return new MutationCandidate.ExpressionSwap(
                        creation,
                        visited => WithoutCopy((BaseObjectCreationExpressionSyntax)visited, index),
                        nameof(CopyOmissionMutator),
                        "",
                        inStaticContext
                    )
                    {
                        ReportTarget = initializer.Expressions[index],
                        SourceOnlyReason = sourceOnly,
                    };
                }
            }
        }
    }

    /// <summary>省略する代入と区切りに残すべき注釈がないことの判定</summary>
    /// <param name="expressions">転記先の初期化子の要素列</param>
    /// <param name="index">省略する要素の位置</param>
    /// <returns>空白以外の trivia を失わない場合に真</returns>
    private static bool CanRemove(SeparatedSyntaxList<ExpressionSyntax> expressions, int index)
    {
        static bool Spacing(SyntaxTrivia trivia) =>
            trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
        if (!expressions[index].DescendantTrivia().All(Spacing))
        {
            return false;
        }

        if (index >= expressions.SeparatorCount)
        {
            return true;
        }

        var separator = expressions.GetSeparator(index);
        return separator.LeadingTrivia.All(Spacing) && separator.TrailingTrivia.All(Spacing);
    }

    /// <summary>指定した転記だけを後続のカンマとともに除いたオブジェクト生成式</summary>
    /// <param name="creation">子孫の書き換えを保持する生成式</param>
    /// <param name="index">除く転記の位置</param>
    /// <returns>構築方法と残りの初期化を保持した生成式</returns>
    private static BaseObjectCreationExpressionSyntax WithoutCopy(
        BaseObjectCreationExpressionSyntax creation,
        int index
    )
    {
        var initializer = creation.Initializer!;
        var entries = initializer.Expressions.GetWithSeparators().RemoveAt(index * 2);
        if (index < initializer.Expressions.SeparatorCount)
        {
            entries = entries.RemoveAt(index * 2);
            var leading = initializer.Expressions[index].GetLeadingTrivia();
            if (
                leading.Count > 0
                && index < initializer.Expressions.Count - 1
                && !initializer
                    .Expressions.GetSeparator(index)
                    .TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia)
            )
            {
                var next = entries[index * 2].AsNode()!;
                entries = entries.Replace(
                    next,
                    next.WithLeadingTrivia(leading.AddRange(next.GetLeadingTrivia()))
                );
            }
        }

        return creation.WithInitializer(
            initializer.WithExpressions(SyntaxFactory.SeparatedList<ExpressionSyntax>(entries))
        );
    }
}
