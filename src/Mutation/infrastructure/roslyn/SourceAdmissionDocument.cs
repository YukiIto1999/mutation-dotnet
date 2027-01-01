using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>一文書一編集の組での文書単位の検査</summary>
/// <remarks>組の中でその文書の編集は一つだけなので文書の診断と抑止の結果は単独の編集と同じ結果</remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>
    /// 抑止器で外し得る Error を含む文書の編集に対する文書単位の抑止の検査
    /// 文書単位で検査できなければ一件ずつの検査に回す処理
    /// </summary>
    private async Task SuppressionVerdictsAsync(
        CSharpCompilation modified,
        Dictionary<SyntaxTree, SyntaxTree> trees,
        Batched[] batch,
        BatchVerdict[] verdicts,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        for (var k = 0; k < batch.Length; k++)
        {
            if (!batch[k].Suppressible || verdicts[k] == BatchVerdict.Rejected)
                continue;
            if (!CompilerSuppression.Available)
            {
                verdicts[k] = BatchVerdict.Undecided;
                continue;
            }

            var rejection = await CompilerSuppression
                .RejectionAsync(
                    modified,
                    trees[batch[k].Original],
                    reach.Suppressors,
                    options!,
                    cancellation
                )
                .ConfigureAwait(false);
            verdicts[k] = rejection is null ? BatchVerdict.Admitted : BatchVerdict.Rejected;
        }
    }

    /// <summary>文書範囲の analyzer の検査(Error はその編集の拒否)</summary>
    private async Task DocumentVerdictsAsync(
        CSharpCompilation modified,
        Dictionary<SyntaxTree, SyntaxTree> trees,
        Batched[] batch,
        BatchVerdict[] verdicts,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        var syntax = modified.WithAnalyzers(reach.Document, options!);
        var documented = modified;
        var analyzable = new Dictionary<SyntaxTree, SyntaxTree>();
        foreach (var tree in trees.Values)
        {
            (documented, analyzable[tree]) = CompilerSuppression.Analyzable(
                documented,
                tree,
                cancellation
            );
        }

        var semantic = documented.WithAnalyzers(reach.Document, options!);
        for (var k = 0; k < batch.Length; k++)
        {
            if (verdicts[k] != BatchVerdict.Admitted)
                continue;
            var tree = trees[batch[k].Original];
            if (
                Rejects(
                    (
                        await syntax
                            .GetAnalysisResultAsync(tree, cancellation)
                            .ConfigureAwait(false)
                    ).GetAllDiagnostics()
                )
                || Rejects(
                    (
                        await semantic
                            .GetAnalysisResultAsync(
                                documented.GetSemanticModel(analyzable[tree]),
                                null,
                                cancellation
                            )
                            .ConfigureAwait(false)
                    ).GetAllDiagnostics()
                )
            )
            {
                verdicts[k] = BatchVerdict.Rejected;
            }
        }
    }

    /// <summary>診断の中にビルドを失敗させるものがあるか</summary>
    private bool Rejects(IEnumerable<Diagnostic> diagnostics) =>
        Volatile.Read(ref analyzerFailed) != 0 || Failing(diagnostics) is not null;
}
