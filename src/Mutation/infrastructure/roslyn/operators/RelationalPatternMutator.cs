using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>関係 pattern の演算子を同系統の別演算子へ置き換える変異の生成</summary>
public sealed class RelationalPatternMutator : IMutationOperator
{
    /// <summary>関係 pattern の演算子から、境界の値の扱いだけが変わる演算子と向きが変わる演算子への対応</summary>
    private static readonly Dictionary<
        SyntaxKind,
        (SyntaxKind Boundary, SyntaxKind Direction)
    > Swaps = new()
    {
        [SyntaxKind.GreaterThanToken] = (
            SyntaxKind.GreaterThanEqualsToken,
            SyntaxKind.LessThanToken
        ),
        [SyntaxKind.GreaterThanEqualsToken] = (
            SyntaxKind.GreaterThanToken,
            SyntaxKind.LessThanEqualsToken
        ),
        [SyntaxKind.LessThanToken] = (
            SyntaxKind.LessThanEqualsToken,
            SyntaxKind.GreaterThanEqualsToken
        ),
        [SyntaxKind.LessThanEqualsToken] = (SyntaxKind.LessThanToken, SyntaxKind.GreaterThanToken),
    };

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node is not RelationalPatternSyntax pattern
            || !Swaps.TryGetValue(pattern.OperatorToken.Kind(), out var swap)
            || PatternSites.Context(pattern) is not { } context
            || PatternSites.IndexOf(context, pattern) is not (>= 0 and var index)
        )
        {
            return [];
        }

        SyntaxKind[] replacements = IsBoundaryUnreachable(pattern, context, model)
            ? [swap.Direction]
            : [swap.Boundary, swap.Direction];
        return replacements
            .Select(kind => (Kind: kind, Swapped: Swap(pattern, kind)))
            .Where(replacement => InPlaceBinding.IsValid(model, pattern, replacement.Swapped))
            .Select(replacement =>
                PatternSites.Candidate(
                    context,
                    visited =>
                        PatternSites.Rewrite<RelationalPatternSyntax>(
                            visited,
                            index,
                            current => Swap(current, replacement.Kind)
                        ),
                    nameof(RelationalPatternMutator),
                    replacement.Swapped.NormalizeWhitespace().ToString(),
                    pattern
                )
            )
            .OfType<MutationCandidate>();
    }

    private static RelationalPatternSyntax Swap(RelationalPatternSyntax pattern, SyntaxKind kind) =>
        pattern.WithOperatorToken(SyntaxFactory.Token(kind).WithTriviaFrom(pattern.OperatorToken));

    /// <summary>境界の値を先の腕か隣の条件が除いていて、境界の扱いを変えても何も変わらないかの判定</summary>
    /// <remarks>not の内側では境界だけの pattern が境界を除いた全ての値を表すため、判定しない</remarks>
    private static bool IsBoundaryUnreachable(
        RelationalPatternSyntax pattern,
        SyntaxNode context,
        SemanticModel model
    ) =>
        !pattern
            .Ancestors()
            .TakeWhile(ancestor => ancestor != context)
            .OfType<UnaryPatternSyntax>()
            .Any()
        && InPlaceBinding.IsUnreachable(
            model,
            pattern,
            SyntaxFactory.ConstantPattern(pattern.Expression).WithTriviaFrom(pattern)
        );
}
