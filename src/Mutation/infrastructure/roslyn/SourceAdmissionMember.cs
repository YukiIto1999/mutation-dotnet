using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>一つの組の編集を全て入れた compilation での、各編集の member と型の範囲の検査</summary>
internal sealed partial class SourceAdmission
{
    /// <summary>一つの組の編集を全て入れた compilation での、各 member の範囲の検査</summary>
    private async Task<BatchVerdict[]> CheckBatchAsync(
        Batched[] batch,
        AdmissionReach reach,
        CancellationToken cancellation
    )
    {
        var verdicts = new BatchVerdict[batch.Length];
        if (Combine(batch, cancellation) is not var (modified, trees, spans))
        {
            Array.Fill(verdicts, BatchVerdict.Undecided);
            return verdicts;
        }

        var models = trees.ToDictionary(
            pair => pair.Key,
            pair => modified.GetSemanticModel(pair.Value)
        );
        for (var k = 0; k < batch.Length; k++)
        {
            verdicts[k] = CompilerVerdict(models[batch[k].Original], spans[k], cancellation);
        }

        await SuppressionVerdictsAsync(modified, trees, batch, verdicts, reach, cancellation)
            .ConfigureAwait(false);
        if (!reach.Member.IsEmpty)
        {
            await MemberVerdictsAsync(
                    modified.WithAnalyzers(reach.Member, options!),
                    models,
                    spans,
                    batch,
                    verdicts,
                    cancellation
                )
                .ConfigureAwait(false);
        }

        if (!reach.Document.IsEmpty)
        {
            await DocumentVerdictsAsync(modified, trees, batch, verdicts, reach, cancellation)
                .ConfigureAwait(false);
        }

        if (!reach.Type.IsEmpty)
        {
            await TypeVerdictsAsync(
                    modified.WithAnalyzers(reach.Type, options!),
                    trees,
                    spans,
                    batch,
                    verdicts,
                    cancellation
                )
                .ConfigureAwait(false);
        }

        return verdicts;
    }

    /// <summary>範囲の検査を通った編集ごとの、member の範囲の analyzer の検査</summary>
    private async Task MemberVerdictsAsync(
        CompilationWithAnalyzers analysis,
        Dictionary<SyntaxTree, SemanticModel> models,
        TextSpan[] spans,
        Batched[] batch,
        BatchVerdict[] verdicts,
        CancellationToken cancellation
    )
    {
        for (var k = 0; k < batch.Length; k++)
        {
            if (verdicts[k] != BatchVerdict.Admitted)
                continue;
            var model = models[batch[k].Original];
            var result = await analysis
                .GetAnalysisResultAsync(model, spans[k], cancellation)
                .ConfigureAwait(false);
            verdicts[k] = AnalyzerVerdict(result.GetAllDiagnostics(), model.SyntaxTree, spans[k]);
        }
    }

    /// <summary>範囲の検査を通った編集ごとの、編集を含む最も外側の型の全ての宣言の検査。組には一つの型に一編集しかないので、型の宣言の診断はその編集のもの</summary>
    private async Task TypeVerdictsAsync(
        CompilationWithAnalyzers analysis,
        Dictionary<SyntaxTree, SyntaxTree> trees,
        TextSpan[] spans,
        Batched[] batch,
        BatchVerdict[] verdicts,
        CancellationToken cancellation
    )
    {
        for (var k = 0; k < batch.Length; k++)
        {
            if (
                verdicts[k] == BatchVerdict.Admitted
                && (
                    await TypeRejectionAsync(
                            analysis,
                            trees[batch[k].Original],
                            spans[k],
                            cancellation
                        )
                        .ConfigureAwait(false)
                        is not null
                    || Volatile.Read(ref analyzerFailed) != 0
                )
            )
            {
                verdicts[k] = BatchVerdict.Rejected;
            }
        }
    }

    /// <summary>member の範囲の compiler の診断による結論。抑止器で外し得る Error だけなら、文書単位の抑止の検査か一件ずつの検査に回す</summary>
    private BatchVerdict CompilerVerdict(
        SemanticModel model,
        TextSpan span,
        CancellationToken cancellation
    )
    {
        if (
            CompilerRejection(model.GetDiagnostics(span, cancellation), out var suppressibleFound)
            is not null
        )
            return BatchVerdict.Rejected;
        return suppressibleFound ? BatchVerdict.Undecided : BatchVerdict.Admitted;
    }

    /// <summary>member の範囲の analyzer の診断による結論。ビルドを失敗させる診断が範囲の外にあれば一件ずつの検査に回す</summary>
    private BatchVerdict AnalyzerVerdict(
        IEnumerable<Diagnostic> diagnostics,
        SyntaxTree tree,
        TextSpan span
    )
    {
        if (Volatile.Read(ref analyzerFailed) != 0)
            return BatchVerdict.Rejected;
        var verdict = BatchVerdict.Admitted;
        foreach (var diagnostic in diagnostics)
        {
            if (!IsFailure(diagnostic))
                continue;
            if (
                diagnostic.Location.SourceTree != tree
                || !span.Contains(diagnostic.Location.SourceSpan)
            )
                return BatchVerdict.Undecided;
            verdict = BatchVerdict.Rejected;
        }

        return verdict;
    }
}
