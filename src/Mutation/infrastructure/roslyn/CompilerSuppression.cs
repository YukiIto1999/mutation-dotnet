using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>一文書の compiler の診断に抑止器をかけた後に Error が残るかの検査</summary>
/// <remarks>
/// 抑止器は警告から昇格した Error を外し得るので文書単位の解析で compiler の診断と抑止の結果を合わせて読む方式
/// 抑止器の判断は診断のある文書だけに依存するとみなす前提
/// </remarks>
internal static class CompilerSuppression
{
    /// <summary>Roslyn が文書単位の解析で compiler の診断を流す内部の analyzer(版の違いで見つからなければ不在)</summary>
    private static readonly DiagnosticAnalyzer? Compiler =
        typeof(CSharpCompilation).Assembly.GetType(
            "Microsoft.CodeAnalysis.Diagnostics.CSharp.CSharpCompilerDiagnosticAnalyzer"
        )
            is { } type
            ? Activator.CreateInstance(type, nonPublic: true) as DiagnosticAnalyzer
            : null;

    /// <summary>
    /// 文書単位で検査できるかの判定
    /// 文書単位で検査できなければ compilation 全体での検査
    /// </summary>
    internal static bool Available => Compiler is not null;

    /// <summary>編集後の文書に残る抑止されない Error</summary>
    /// <param name="modified">編集を反映した compilation</param>
    /// <param name="edited">編集後の文書</param>
    /// <param name="suppressors">対象の抑止器</param>
    /// <param name="options">analyzer の実行設定</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>残る最初の Error(無ければ不在)</returns>
    internal static async Task<Diagnostic?> RejectionAsync(
        CSharpCompilation modified,
        SyntaxTree edited,
        ImmutableArray<DiagnosticAnalyzer> suppressors,
        CompilationWithAnalyzersOptions options,
        CancellationToken cancellation
    )
    {
        var syntax = await modified
            .WithAnalyzers([Compiler!, .. suppressors], options)
            .GetAnalysisResultAsync(edited, cancellation)
            .ConfigureAwait(false);
        var (compilation, tree) = Analyzable(modified, edited, cancellation);
        var semantic = await compilation
            .WithAnalyzers([Compiler!, .. suppressors], options)
            .GetAnalysisResultAsync(compilation.GetSemanticModel(tree), null, cancellation)
            .ConfigureAwait(false);
        return syntax
            .GetAllDiagnostics()
            .Concat(semantic.GetAllDiagnostics())
            .FirstOrDefault(d => !d.IsSuppressed && d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>文書単位の解析で semantic model の動作を走らせられる compilation と文書</summary>
    /// <remarks>
    /// 文書の注釈を普通の comment として読む設定の木では Roslyn の単一文書の解析で semantic model の動作は未実行
    /// その場合は注釈を構文として読み注釈の診断は出さない設定で同じ本文を読み直す処理
    /// </remarks>
    /// <param name="modified">編集を反映した compilation</param>
    /// <param name="edited">編集後の文書</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>解析に使う compilation と文書</returns>
    internal static (CSharpCompilation Compilation, SyntaxTree Tree) Analyzable(
        CSharpCompilation modified,
        SyntaxTree edited,
        CancellationToken cancellation
    )
    {
        if (edited.Options.DocumentationMode != DocumentationMode.None)
        {
            return (modified, edited);
        }

        var parsed = CSharpSyntaxTree.ParseText(
            edited.GetText(cancellation),
            ((CSharpParseOptions)edited.Options).WithDocumentationMode(DocumentationMode.Parse),
            edited.FilePath,
            cancellation
        );
        return (modified.ReplaceSyntaxTree(edited, parsed), parsed);
    }
}
