using Microsoft.CodeAnalysis;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>Math method を対へ置き換える変異の生成</summary>
public sealed class MathMethodMutator : IMutationOperator
{
    /// <summary>Math / MathF の対の入れ替え仕様</summary>
    private static readonly MethodPairSpec Spec = new(
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["Min"] = ["Max"],
            ["Max"] = ["Min"],
            ["Floor"] = ["Ceiling"],
            ["Ceiling"] = ["Floor"],
        },
        method =>
            method.ContainingType
                is {
                    Name: "Math" or "MathF",
                    ContainingNamespace:
                    { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                },
        nameof(MathMethodMutator)
    );

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        MethodPairSwaps.Candidates(node, model, Spec);
}
