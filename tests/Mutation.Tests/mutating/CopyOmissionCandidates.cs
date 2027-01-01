using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;

namespace Mutation.Tests;

/// <summary>断片から候補を生成する処理(構築時の転記漏れの検査で共有)</summary>
internal static class CopyOmissionCandidates
{
    /// <summary>断片から転記漏れ演算子が生成する全候補</summary>
    /// <param name="tree">初期化子を含むソースの構文木</param>
    /// <param name="model">初期化子の束縛</param>
    /// <returns>転記漏れの候補の配列</returns>
    public static MutationCandidate[] Candidates(SyntaxTree tree, SemanticModel model)
    {
        var op = new CopyOmissionMutator();
        return
        [
            .. tree.GetRoot()
                .DescendantNodes()
                .OfType<BaseObjectCreationExpressionSyntax>()
                .SelectMany(creation => op.Candidates(creation, model)),
        ];
    }
}
