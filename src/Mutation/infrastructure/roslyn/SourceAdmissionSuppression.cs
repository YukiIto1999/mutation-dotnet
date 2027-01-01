using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>警告から昇格した Error を抑止器が外し得るかの判断と抑止器をかけた検査</summary>
internal sealed partial class SourceAdmission
{
    /// <summary>抑止器で外し得る Error を含む元の文書かの記録</summary>
    private readonly ConcurrentDictionary<SyntaxTree, bool> suppressibleDocuments = [];

    /// <summary>抑止器が外し得る診断の ID</summary>
    private HashSet<string>? suppressible;

    /// <summary>
    /// 抑止器で外せない compiler の Error
    /// 昇格した警告だけが残る場合に抑止の検査が要ることを伝える処理
    /// </summary>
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

    /// <summary>
    /// 元の文書に抑止器で外し得る Error があるかの判定
    /// 抑止器の判断が文書全体の編集に依存する可能性
    /// </summary>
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

    /// <summary>抑止器が外し得る診断かの判定(ここで決めるのは実行経路だけ)</summary>
    private bool CanSuppress(string id) =>
        LazyInitializer.EnsureInitialized(ref suppressible, ReadSuppressions).Contains(id);

    /// <summary>
    /// 抑止対象の読み込み
    /// 読み取れない場合は以後の判定を確定に使わない扱い
    /// </summary>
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
