using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集を schemata で実行してよいか調べる。拒否の最終判断は通常の SDK ビルドが行う。</summary>
internal sealed class SourceAdmission : IDisposable
{
    private readonly GeneratorExecution.GeneratorLoadContext context = new();
    private readonly CSharpCompilation ordinary;
    private readonly ImmutableArray<DiagnosticAnalyzer> analyzers;
    private readonly CompilationWithAnalyzersOptions? options;
    private readonly EditedGeneratorInputs? generatorInputs;
    private readonly bool needsSdk;
    private bool? baselineRejected;
    private int analyzerFailed;

    internal SourceAdmission(LoadedTarget target, CancellationToken cancellation)
    {
        var arguments = target.Arguments;
        ordinary = target.OriginalCompilation.WithOptions(arguments.CompilationOptions);
        try
        {
            var analyzerOptions = GeneratorOptions.Read(arguments.AnalyzerConfigPaths);
            ordinary = ordinary.WithOptions(ordinary.Options.WithSyntaxTreeOptionsProvider(analyzerOptions?.DiagnosticOptions));
            if (arguments.AnalyzerReferences.IsDefaultOrEmpty)
            {
                return;
            }
            var loaded = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
            var generators = ImmutableArray.CreateBuilder<ISourceGenerator>();
            var loader = new GeneratorExecution.PathAnalyzerAssemblyLoader(context);
            var loadFailed = false;
            void ObserveFailure(object? sender, AnalyzerLoadFailureEventArgs failure) =>
                loadFailed |= failure.ErrorCode != AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers;
            var references = arguments.ResolveAnalyzerReferences(loader).ToArray();
            if (references.Length != arguments.AnalyzerReferences.Length)
            {
                needsSdk = true;
                return;
            }
            foreach (var reference in references)
            {
                if (reference is not AnalyzerFileReference file)
                {
                    needsSdk = true;
                    return;
                }
                file.AnalyzerLoadFailed += ObserveFailure;
                if (!arguments.SkipAnalyzers) loaded.AddRange(file.GetAnalyzers(LanguageNames.CSharp));
                generators.AddRange(file.GetGenerators(LanguageNames.CSharp));
                file.AnalyzerLoadFailed -= ObserveFailure;
            }
            analyzers = loaded.ToImmutable();
            needsSdk = loadFailed;
            var files = arguments.AdditionalFiles.Select(f => (AdditionalText)new GeneratorExecution.FileAdditionalText(f.Path)).ToImmutableArray();
            options = new CompilationWithAnalyzersOptions(analyzerOptions is null ? new AnalyzerOptions(files) : new AnalyzerOptions(files, analyzerOptions),
                onAnalyzerException: (_, _, _) => Volatile.Write(ref analyzerFailed, 1),
                concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false);
            if (!loadFailed && generators.Count != 0)
            {
                generatorInputs = new EditedGeneratorInputs(ordinary, target, generators.ToImmutable(), files, analyzerOptions, cancellation);
            }
        }
        catch (Exception failure) when (failure is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            needsSdk = true;
        }
    }

    internal async ValueTask<bool> RequiresSourceAsync(SyntaxTree original, SyntaxTree edited, CancellationToken cancellation)
    {
        if (needsSdk || Volatile.Read(ref analyzerFailed) != 0 || generatorInputs?.RequiresSource(original, edited, cancellation) == true) return true;
        // 元版ですでに SDK と一致しなければ、元の診断を編集の診断から差し引かない。
        baselineRejected ??= await RejectedAsync(ordinary, cancellation).ConfigureAwait(false);
        return baselineRejected.Value || await RejectedAsync(ordinary.ReplaceSyntaxTree(original, edited), cancellation).ConfigureAwait(false);
    }

    private async ValueTask<bool> RejectedAsync(CSharpCompilation compilation, CancellationToken cancellation)
    {
        var diagnostics = analyzers.IsDefaultOrEmpty
            ? compilation.GetDiagnostics(cancellation)
            : await compilation.WithAnalyzers(analyzers, options!).GetAllDiagnosticsAsync(cancellation).ConfigureAwait(false);
        return Volatile.Read(ref analyzerFailed) != 0 || diagnostics.Any(d => !d.IsSuppressed && (d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "AD0002"));
    }

    public void Dispose() => context.Unload();
}
