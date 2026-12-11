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
    internal static bool IsValid(SemanticModel model, SyntaxNode original, SyntaxNode replacement) =>
        BindReplacement(model, original, replacement) is not null;

    /// <summary>式の単体置換の成立と三項化による型の共有可否</summary>
    /// <param name="model">元の構文木の意味解析</param>
    /// <param name="original">元の構文木上の置換元の式</param>
    /// <param name="replacement">単体置換後の式</param>
    /// <param name="sourceOnlyReason">三項化で元の型や定数束縛を保てない場合の理由</param>
    /// <returns>単体置換後の member に error がなければ真</returns>
    internal static bool TryBindExpression(
        SemanticModel model,
        ExpressionSyntax original,
        ExpressionSyntax replacement,
        out string? sourceOnlyReason
    )
    {
        sourceOnlyReason = null;
        if (BindReplacement(model, original, replacement) is not { } bound)
        {
            return false;
        }

        var before = model.GetTypeInfo(original);
        var after = bound.Model.GetTypeInfo((ExpressionSyntax)bound.Node);
        var symbols = SymbolEqualityComparer.Default;
        if (
            !symbols.Equals(before.Type, after.Type)
            || !symbols.Equals(before.ConvertedType, after.ConvertedType)
            || model.GetConstantValue(original).HasValue
            || bound.Model.GetConstantValue(bound.Node).HasValue
        )
        {
            sourceOnlyReason = "expression-binding";
        }

        return true;
    }

    /// <summary>置換後の member が成立する意味解析の取得</summary>
    /// <param name="model">元の構文木の意味解析</param>
    /// <param name="original">元の構文木上の置換元 node</param>
    /// <param name="replacement">置換後の node</param>
    /// <returns>置換後の node と意味解析。不成立なら不在</returns>
    private static (SemanticModel Model, SyntaxNode Node)? BindReplacement(
        SemanticModel model,
        SyntaxNode original,
        SyntaxNode replacement
    )
    {
        var tree = original.SyntaxTree;
        if (Owner(original) is null || !model.Compilation.ContainsSyntaxTree(tree))
        {
            return null;
        }

        var marker = new SyntaxAnnotation();
        var root = tree.GetRoot().ReplaceNode(original, replacement.WithAdditionalAnnotations(marker));
        var mutatedTree = tree.WithRootAndOptions(root, tree.Options);
        var mutatedModel = model.Compilation.ReplaceSyntaxTree(tree, mutatedTree).GetSemanticModel(mutatedTree);
        var mutated = mutatedTree.GetRoot().GetAnnotatedNodes(marker).Single();
        return Owner(mutated) is { } owner
            && !mutatedModel.GetDiagnostics(owner.Span).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            && KeepsSwitchCoverage(mutatedModel, mutated)
            ? (mutatedModel, mutated)
            : null;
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

    /// <summary>置換が診断へ影響し得る同じ束縛単位</summary>
    /// <param name="node">置換位置を含む構文 node</param>
    /// <returns>最も内側の member か最上位ステートメントを含む文書</returns>
    private static SyntaxNode? Owner(SyntaxNode node)
    {
        var member = node.AncestorsAndSelf()
            .OfType<MemberDeclarationSyntax>()
            .FirstOrDefault(member => member is not (BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax));
        return member is GlobalStatementSyntax global ? global.Parent : member;
    }
}
