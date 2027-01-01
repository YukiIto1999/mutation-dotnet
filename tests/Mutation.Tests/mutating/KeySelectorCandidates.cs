using Microsoft.CodeAnalysis;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;

namespace Mutation.Tests;

/// <summary>断片から候補を生成する処理(キー選択の取り違えの検査で共有)</summary>
internal static class KeySelectorCandidates
{
    /// <summary>断片からキー選択の演算子が生成する全候補</summary>
    /// <param name="tree">断片の構文木</param>
    /// <param name="model">断片の束縛</param>
    /// <returns>キー選択の取り違えの候補の配列</returns>
    public static MutationCandidate[] Candidates(SyntaxTree tree, SemanticModel model)
    {
        var op = new KeySelectorMutator();
        return
        [
            .. tree.GetRoot()
                .DescendantNodesAndSelf()
                .SelectMany(node => op.Candidates(node, model)),
        ];
    }
}
