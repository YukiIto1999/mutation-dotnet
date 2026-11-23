using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>式単体の投機的束縛では見えない不成立の pattern と確定代入の検査</summary>
internal static class InPlaceBinding
{
    /// <summary>元の位置で置換後の member が成立するかの判定</summary>
    /// <param name="model">元の構文木の意味解析</param>
    /// <param name="original">元の構文木上の置換元 node</param>
    /// <param name="replacement">置換後の node</param>
    /// <returns>置換後に error がなく対象の switch 式が網羅的なら真</returns>
    internal static bool IsValid(SemanticModel model, SyntaxNode original, SyntaxNode replacement)
    {
        var tree = original.SyntaxTree;
        if (Owner(original) is null || !model.Compilation.ContainsSyntaxTree(tree))
        {
            return false;
        }

        var marker = new SyntaxAnnotation();
        var root = tree.GetRoot().ReplaceNode(original, replacement.WithAdditionalAnnotations(marker));
        var mutatedTree = tree.WithRootAndOptions(root, tree.Options);
        var mutatedModel = model.Compilation.ReplaceSyntaxTree(tree, mutatedTree).GetSemanticModel(mutatedTree);
        var mutated = mutatedTree.GetRoot().GetAnnotatedNodes(marker).Single();
        return Owner(mutated) is { } owner
            && !mutatedModel.GetDiagnostics(owner.Span).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            && KeepsSwitchCoverage(mutatedModel, mutated);
    }

    /// <summary>switch 式の pattern を置換した後の網羅性</summary>
    private static bool KeepsSwitchCoverage(SemanticModel model, SyntaxNode mutated)
    {
        if (mutated is not PatternSyntax)
        {
            return true;
        }

        var arm = mutated.Ancestors().OfType<SwitchExpressionArmSyntax>().FirstOrDefault();
        return arm?.Parent is not SwitchExpressionSyntax expression
            || model.GetOperation(expression) is ISwitchExpressionOperation { IsExhaustive: true };
    }

    /// <summary>束縛の単位になる型 member。型と namespace の宣言そのものは除く</summary>
    private static MemberDeclarationSyntax? Owner(SyntaxNode node) =>
        node.AncestorsAndSelf()
            .OfType<MemberDeclarationSyntax>()
            .FirstOrDefault(member => member is not (BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax));
}
