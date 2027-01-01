using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>編集を含む最も外側の型の全ての宣言で symbol の動作を持つ analyzer を走らせる検査</summary>
/// <remarks>
/// 型の symbol の動作は型の全ての partial 宣言を読み編集した member の外の宣言に報告し得る動作
/// 範囲を絞った解析では範囲と交わる型の symbol の動作は走るが範囲の外の診断は破棄
/// symbol の動作は自身の symbol の宣言だけを読んで報告するとみなして最も外側の型の宣言ごとにその範囲を解析
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>編集を含む最も外側の型の宣言に出る診断のうちビルドを失敗させる最初の診断</summary>
    /// <param name="analysis">編集を反映した compilation に型の範囲の analyzer をかけた解析</param>
    /// <param name="tree">編集後の文書</param>
    /// <param name="member">編集を含む member の編集後の範囲(不在なら文書の全ての型と文書全体)</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>ビルドを失敗させる最初の診断(無ければ不在)</returns>
    private static async Task<Diagnostic?> TypeRejectionAsync(
        CompilationWithAnalyzers analysis,
        SyntaxTree tree,
        TextSpan? member,
        CancellationToken cancellation
    )
    {
        var compilation = (CSharpCompilation)analysis.Compilation;
        foreach (var (declared, span) in Declarations(compilation, tree, member, cancellation))
        {
            var result = await analysis
                .GetAnalysisResultAsync(compilation.GetSemanticModel(declared), span, cancellation)
                .ConfigureAwait(false);
            if (Failing(result.GetAllDiagnostics()) is { } failing)
            {
                return failing;
            }
        }

        return null;
    }

    /// <summary>
    /// 解析する文書と範囲
    /// member を含む最も外側の型の全ての宣言か文書全体とその文書の型に対する他の文書での宣言
    /// </summary>
    private static IEnumerable<(SyntaxTree Tree, TextSpan? Span)> Declarations(
        CSharpCompilation compilation,
        SyntaxTree tree,
        TextSpan? member,
        CancellationToken cancellation
    )
    {
        var root = tree.GetRoot(cancellation);
        var model = compilation.GetSemanticModel(tree);
        if (member is { } span)
        {
            return Enclosing(model, span, cancellation)
                .DeclaringSyntaxReferences.Select(reference =>
                    (reference.SyntaxTree, (TextSpan?)reference.Span)
                );
        }

        // トップレベル文は宣言の syntax を持たない Program 型の中身
        var program = model
            .GetDeclaredSymbol((CompilationUnitSyntax)root, cancellation)
            ?.ContainingType;
        var elsewhere = root.DescendantNodes(node =>
                node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax
            )
            .OfType<BaseTypeDeclarationSyntax>()
            .Select(declaration => model.GetDeclaredSymbol(declaration, cancellation))
            .Append(program)
            .SelectMany(type => type?.DeclaringSyntaxReferences ?? [])
            .Where(reference => reference.SyntaxTree != tree)
            .Select(reference => (reference.SyntaxTree, (TextSpan?)reference.Span));
        return [(tree, null), .. elsewhere];
    }

    /// <summary>member を宣言する最も外側の型</summary>
    /// <remarks>EditScope の member は型に宣言された method・property・event に限られるので最も外側の型は必ず存在</remarks>
    private static INamedTypeSymbol Enclosing(
        SemanticModel model,
        TextSpan member,
        CancellationToken cancellation
    )
    {
        var node = model.SyntaxTree.GetRoot(cancellation).FindNode(member);
        return model.GetDeclaredSymbol(
            node.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().Last(),
            cancellation
        )!;
    }
}
