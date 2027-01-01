using Microsoft.CodeAnalysis;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>LINQ メソッドを同じ型の別の LINQ メソッドへ置き換える変異の生成</summary>
public sealed class LinqMethodMutator : IMutationOperator
{
    /// <summary>
    /// Enumerable / Queryable の入れ替え仕様
    /// 戻り値の型が変わる入れ替えは束縛の検査で除外
    /// </summary>
    private static readonly MethodPairSpec Spec = new(
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["First"] = ["Last", "FirstOrDefault"],
            ["Last"] = ["First"],
            ["FirstOrDefault"] = ["LastOrDefault", "First"],
            ["LastOrDefault"] = ["FirstOrDefault"],
            ["Single"] = ["SingleOrDefault"],
            ["SingleOrDefault"] = ["Single"],
            ["Min"] = ["Max"],
            ["Max"] = ["Min"],
            ["MinBy"] = ["MaxBy"],
            ["MaxBy"] = ["MinBy"],
            ["Sum"] = ["Max"],
            ["Count"] = ["Sum"],
            ["Average"] = ["Min"],
            ["Order"] = ["OrderDescending"],
            ["OrderDescending"] = ["Order"],
            ["OrderBy"] = ["OrderByDescending"],
            ["OrderByDescending"] = ["OrderBy"],
            ["ThenBy"] = ["ThenByDescending"],
            ["ThenByDescending"] = ["ThenBy"],
            ["Reverse"] = ["AsEnumerable"],
            ["AsEnumerable"] = ["Reverse"],
            ["Any"] = ["All"],
            ["All"] = ["Any"],
            ["Skip"] = ["Take"],
            ["Take"] = ["Skip"],
            ["SkipWhile"] = ["TakeWhile"],
            ["TakeWhile"] = ["SkipWhile"],
            ["SkipLast"] = ["TakeLast"],
            ["TakeLast"] = ["SkipLast"],
            ["Union"] = ["Intersect"],
            ["Intersect"] = ["Union"],
            ["UnionBy"] = ["IntersectBy"],
            ["IntersectBy"] = ["UnionBy"],
            ["Concat"] = ["Except"],
            ["Except"] = ["Concat"],
            ["Append"] = ["Prepend"],
            ["Prepend"] = ["Append"],
        },
        method =>
            method.ContainingType.Locations.Any(location => location.IsInMetadata)
            && method.ContainingType
                is {
                    Name: "Enumerable" or "Queryable",
                    ContainingNamespace:
                    {
                        Name: "Linq",
                        ContainingNamespace:
                        { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                    }
                },
        nameof(LinqMethodMutator)
    );

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        MethodPairSwaps.Candidates(node, model, Spec);
}
