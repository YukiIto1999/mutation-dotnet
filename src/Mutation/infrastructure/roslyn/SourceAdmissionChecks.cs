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

    /// <summary>抑止器が外し得る診断の ID</summary>
    private HashSet<string>? suppressible;

    /// <summary>編集が及ぶ範囲に現れる、ビルドを失敗させる診断</summary>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="reached">範囲ごとの analyzer</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>ビルドを失敗させる最初の診断。無ければ不在</returns>
    private async Task<Diagnostic?> RejectionAsync(
        SyntaxTree original,
        SyntaxTree edited,
        AdmissionReach reached,
        CancellationToken cancellation
    )
    {
        var modified = ordinary.ReplaceSyntaxTree(original, edited);
        var model = modified.GetSemanticModel(edited);
        var scope = EditScope.Of(original, edited, cancellation);
        if (
            CompilerRejection(
                model.GetDiagnostics(scope.Member, cancellation),
                out var suppressibleFound
            ) is
            { } rejection
        )
        {
            return rejection;
        }

        if (
            (suppressibleFound || HasSuppressible(original, cancellation))
            && await SuppressionRejectionAsync(modified, edited, reached, cancellation)
                .ConfigureAwait(false)
                is { } suppressed
        )
        {
            return suppressed;
        }

        if (
            scope.RemovesReferences
            && reached.CompilerWide
            && await WideRejectionAsync(modified, reached, cancellation).ConfigureAwait(false)
                is { } wide
        )
        {
            return wide;
        }

        if (
            await LocalRejectionAsync(modified, model, scope, reached, cancellation)
                .ConfigureAwait(false) is
            { } local
        )
        {
            return local;
        }

        return scope.RemovesReferences && !reached.Whole.IsEmpty
            ? await RejectionAsync(modified, reached.Whole, cancellation).ConfigureAwait(false)
            : null;
    }

    /// <summary>compilation 全体に analyzer をかけた検査の、ビルドを失敗させる最初の診断</summary>
    /// <param name="compilation">調べる compilation</param>
    /// <param name="selected">かける analyzer と抑止器</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>ビルドを失敗させる最初の診断。無ければ不在</returns>
    private async Task<Diagnostic?> RejectionAsync(
        CSharpCompilation compilation,
        ImmutableArray<DiagnosticAnalyzer> selected,
        CancellationToken cancellation
    ) =>
        Failing(
            selected.IsEmpty
                ? compilation.GetDiagnostics(cancellation)
                : await compilation
                    .WithAnalyzers(selected, options!)
                    .GetAllDiagnosticsAsync(cancellation)
                    .ConfigureAwait(false)
        );

    /// <summary>抑止器で外せない compiler の Error。昇格した警告だけが残る場合は抑止の検査が要ることを伝える</summary>
    private Diagnostic? CompilerRejection(
        ImmutableArray<Diagnostic> diagnostics,
        out bool suppressibleFound
    )
    {
        suppressibleFound = false;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.IsSuppressed || diagnostic.Severity != DiagnosticSeverity.Error)
                continue;
            if (
                diagnostic.DefaultSeverity == DiagnosticSeverity.Error
                || !CanSuppress(diagnostic.Id)
            )
                return diagnostic;
            suppressibleFound = true;
        }

        return null;
    }

    /// <summary>member と型と文書の範囲で走らせる analyzer の検査の、ビルドを失敗させる最初の診断</summary>
    private async Task<Diagnostic?> LocalRejectionAsync(
        CSharpCompilation modified,
        SemanticModel model,
        EditScope scope,
        AdmissionReach reached,
        CancellationToken cancellation
    )
    {
        if (!reached.Member.IsEmpty)
        {
            var result = await modified
                .WithAnalyzers(reached.Member, options!)
                .GetAnalysisResultAsync(model, scope.Member, cancellation)
                .ConfigureAwait(false);
            if (Failing(result.GetAllDiagnostics()) is { } member)
            {
                return member;
            }
        }

        if (
            !reached.Type.IsEmpty
            && await TypeRejectionAsync(
                    modified.WithAnalyzers(reached.Type, options!),
                    model.SyntaxTree,
                    scope.Member,
                    cancellation
                )
                .ConfigureAwait(false)
                is { } type
        )
        {
            return type;
        }

        if (reached.Document.IsEmpty)
        {
            return null;
        }

        var analysis = modified.WithAnalyzers(reached.Document, options!);
        var syntax = await analysis
            .GetAnalysisResultAsync(model.SyntaxTree, cancellation)
            .ConfigureAwait(false);
        if (Failing(syntax.GetAllDiagnostics()) is { } document)
        {
            return document;
        }

        var (compilation, tree) = CompilerSuppression.Analyzable(
            modified,
            model.SyntaxTree,
            cancellation
        );
        var semantic = await compilation
            .WithAnalyzers(reached.Document, options!)
            .GetAnalysisResultAsync(compilation.GetSemanticModel(tree), null, cancellation)
            .ConfigureAwait(false);
        return Failing(semantic.GetAllDiagnostics());
    }

    /// <summary>警告から昇格した Error に抑止器をかけた文書単位の検査</summary>
    private Task<Diagnostic?> SuppressionRejectionAsync(
        CSharpCompilation modified,
        SyntaxTree edited,
        AdmissionReach reached,
        CancellationToken cancellation
    ) =>
        CompilerSuppression.Available
            ? CompilerSuppression.RejectionAsync(
                modified,
                edited,
                reached.Suppressors,
                options!,
                cancellation
            )
            : RejectionAsync(modified, reached.Checked, cancellation);

    /// <summary>compilation 全体の解析でしか出ない未使用の宣言の警告の検査</summary>
    private async Task<Diagnostic?> WideRejectionAsync(
        CSharpCompilation modified,
        AdmissionReach reached,
        CancellationToken cancellation
    )
    {
        var found = modified
            .GetDiagnostics(cancellation)
            .Where(d =>
                !d.IsSuppressed
                && d.Severity == DiagnosticSeverity.Error
                && AdmissionReach.IsCompilationLevel(d.Id)
            )
            .ToArray();
        if (found.Length == 0)
        {
            return null;
        }

        return found.FirstOrDefault(d => !CanSuppress(d.Id))
            ?? await RejectionAsync(modified, reached.Checked, cancellation).ConfigureAwait(false);
    }

    /// <summary>元の文書に抑止器で外し得る Error があるか。抑止器の判断は文書全体の編集に依存し得る</summary>
    private bool HasSuppressible(SyntaxTree original, CancellationToken cancellation) =>
        suppressibleDocuments.GetOrAdd(
            original,
            tree =>
                ordinary
                    .GetSemanticModel(tree)
                    .GetDiagnostics(cancellationToken: cancellation)
                    .Any(d =>
                        !d.IsSuppressed
                        && d.Severity == DiagnosticSeverity.Error
                        && d.DefaultSeverity != DiagnosticSeverity.Error
                        && CanSuppress(d.Id)
                    )
        );

    /// <summary>抑止器が外し得る診断か。ここで決めるのは実行経路だけ</summary>
    private bool CanSuppress(string id) =>
        LazyInitializer.EnsureInitialized(ref suppressible, ReadSuppressions).Contains(id);

    /// <summary>抑止対象の読み込み。読み取れない場合は以後の判定を確定に使わない</summary>
    private HashSet<string> ReadSuppressions()
    {
        try
        {
            return analyzers
                .OfType<DiagnosticSuppressor>()
                .SelectMany(analyzer => analyzer.SupportedSuppressions)
                .Select(descriptor => descriptor.SuppressedDiagnosticId)
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception failure)
            when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            Volatile.Write(ref analyzerFailed, 1);
            return [];
        }
    }
}
