using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>関係 pattern の演算子を同系統の別演算子へ置き換える変異の生成</summary>
public sealed class RelationalPatternMutator : IMutationOperator
{
    /// <summary>関係 pattern の演算子から入れ替え先の列への対応</summary>
    private static readonly Dictionary<SyntaxKind, SyntaxKind[]> Swaps = new()
    {
        [SyntaxKind.GreaterThanToken] = [SyntaxKind.GreaterThanEqualsToken, SyntaxKind.LessThanToken],
        [SyntaxKind.GreaterThanEqualsToken] = [SyntaxKind.GreaterThanToken, SyntaxKind.LessThanEqualsToken],
        [SyntaxKind.LessThanToken] = [SyntaxKind.LessThanEqualsToken, SyntaxKind.GreaterThanEqualsToken],
        [SyntaxKind.LessThanEqualsToken] = [SyntaxKind.LessThanToken, SyntaxKind.GreaterThanToken],
    };

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (node is not RelationalPatternSyntax pattern || !Swaps.TryGetValue(pattern.OperatorToken.Kind(), out var replacements))
        {
            yield break;
        }

        if (PatternSites.Context(pattern) is not { } context)
        {
            yield break;
        }

        var patternIndex = PatternSites.IndexOf(context, pattern);
        if (patternIndex < 0)
        {
            yield break;
        }

        foreach (var replacementKind in replacements)
        {
            if (!RelationalPatternSafety.IsSafeReplacement(context, patternIndex, replacementKind, model))
            {
                continue;
            }

            var replacement = pattern.WithOperatorToken(SyntaxFactory.Token(replacementKind));
            var candidate = PatternSites.Candidate(
                context,
                visited => PatternSites.Rewrite<RelationalPatternSyntax>(
                    visited,
                    patternIndex,
                    current => current.WithOperatorToken(SyntaxFactory.Token(replacementKind))
                ),
                nameof(RelationalPatternMutator),
                replacement.NormalizeWhitespace().ToString(),
                pattern
            );
            if (candidate is not null)
            {
                yield return candidate;
            }
        }
    }
}
