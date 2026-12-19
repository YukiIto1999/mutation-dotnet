using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>一つの単体編集の範囲を絞った検査。編集ごとの検査は並行に呼ばれ得る</summary>
internal sealed partial class SourceAdmission
{
    /// <summary>抑止器で外し得る Error を含む元の文書かの記録</summary>
    private readonly ConcurrentDictionary<SyntaxTree, bool> suppressibleDocuments = [];

    /// <summary>範囲の算出と元版の全体検査を一度だけ始める排他</summary>
    private readonly Lock starting = new();
    private Task<AdmissionReach>? reach;
    private Task<bool>? baselineRejected;
    private HashSet<string>? suppressible;

    /// <summary>編集が及ぶ範囲に Error が現れるか</summary>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="reached">範囲ごとの analyzer</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>SDK ビルドへ回すなら真</returns>
    private async Task<bool> RejectsEditAsync(SyntaxTree original, SyntaxTree edited, AdmissionReach reached, CancellationToken cancellation)
    {
        var modified = ordinary.ReplaceSyntaxTree(original, edited);
        var model = modified.GetSemanticModel(edited);
        var scope = EditScope.Of(original, edited, cancellation);
        var suppressibleFound = false;
        foreach (var diagnostic in model.GetDiagnostics(scope.Member, cancellation))
        {
            if (diagnostic.IsSuppressed || diagnostic.Severity != DiagnosticSeverity.Error) continue;
            if (diagnostic.DefaultSeverity == DiagnosticSeverity.Error || !CanSuppress(diagnostic.Id)) return true;
            suppressibleFound = true;
        }

        if ((suppressibleFound || HasSuppressible(original, cancellation))
            && await SuppressionRejectsAsync(modified, edited, reached, cancellation).ConfigureAwait(false))
        {
            return true;
        }

        if (scope.RemovesReferences && reached.CompilerWide && await WideRejectsAsync(modified, reached, cancellation).ConfigureAwait(false))
        {
            return true;
        }

        return await LocalRejectsAsync(modified, model, scope, reached, cancellation).ConfigureAwait(false)
            || (scope.RemovesReferences && !reached.Whole.IsEmpty && await RejectedAsync(modified, reached.Whole, cancellation).ConfigureAwait(false));
    }

    /// <summary>member と型と文書の範囲で走らせる analyzer の検査</summary>
    private async Task<bool> LocalRejectsAsync(CSharpCompilation modified, SemanticModel model, EditScope scope, AdmissionReach reached, CancellationToken cancellation)
    {
        if (!reached.Member.IsEmpty)
        {
            var result = await modified.WithAnalyzers(reached.Member, options!).GetAnalysisResultAsync(model, scope.Member, cancellation).ConfigureAwait(false);
            if (Rejects(result.GetAllDiagnostics()))
            {
                return true;
            }
        }

        if (!reached.Type.IsEmpty
            && await TypeRejectsAsync(modified.WithAnalyzers(reached.Type, options!), model.SyntaxTree, scope.Member, cancellation).ConfigureAwait(false))
        {
            return true;
        }

        if (reached.Document.IsEmpty)
        {
            return false;
        }

        var analysis = modified.WithAnalyzers(reached.Document, options!);
        var syntax = await analysis.GetAnalysisResultAsync(model.SyntaxTree, cancellation).ConfigureAwait(false);
        if (Rejects(syntax.GetAllDiagnostics()))
        {
            return true;
        }

        var (compilation, tree) = CompilerSuppression.Analyzable(modified, model.SyntaxTree, cancellation);
        var semantic = await compilation.WithAnalyzers(reached.Document, options!)
            .GetAnalysisResultAsync(compilation.GetSemanticModel(tree), null, cancellation).ConfigureAwait(false);
        return Rejects(semantic.GetAllDiagnostics());
    }

    /// <summary>警告から昇格した Error に抑止器をかけた文書単位の検査</summary>
    private Task<bool> SuppressionRejectsAsync(CSharpCompilation modified, SyntaxTree edited, AdmissionReach reached, CancellationToken cancellation) =>
        CompilerSuppression.Available
            ? CompilerSuppression.RejectsAsync(modified, edited, reached.Suppressors, options!, cancellation)
            : RejectedAsync(modified, reached.Checked, cancellation);

    /// <summary>compilation 全体の解析でしか出ない未使用の宣言の警告の検査</summary>
    private async Task<bool> WideRejectsAsync(CSharpCompilation modified, AdmissionReach reached, CancellationToken cancellation)
    {
        var found = modified.GetDiagnostics(cancellation)
            .Where(d => !d.IsSuppressed && d.Severity == DiagnosticSeverity.Error && AdmissionReach.IsCompilationLevel(d.Id))
            .Select(d => d.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (found.Count == 0)
        {
            return false;
        }

        return !found.All(CanSuppress) || await RejectedAsync(modified, reached.Checked, cancellation).ConfigureAwait(false);
    }

    /// <summary>元の文書に抑止器で外し得る Error があるか。抑止器の判断は文書全体の編集に依存し得る</summary>
    private bool HasSuppressible(SyntaxTree original, CancellationToken cancellation) =>
        suppressibleDocuments.GetOrAdd(original, tree => ordinary.GetSemanticModel(tree).GetDiagnostics(cancellationToken: cancellation)
            .Any(d => !d.IsSuppressed && d.Severity == DiagnosticSeverity.Error && d.DefaultSeverity != DiagnosticSeverity.Error && CanSuppress(d.Id)));

    /// <summary>抑止器が外し得る診断か。ここで決めるのは実行経路だけ</summary>
    private bool CanSuppress(string id)
    {
        try
        {
            return LazyInitializer.EnsureInitialized(ref suppressible, () => analyzers.OfType<DiagnosticSuppressor>()
                .SelectMany(analyzer => analyzer.SupportedSuppressions)
                .Select(descriptor => descriptor.SuppressedDiagnosticId)
                .ToHashSet(StringComparer.Ordinal)).Contains(id);
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            Volatile.Write(ref analyzerFailed, 1);
            return false;
        }
    }
}
