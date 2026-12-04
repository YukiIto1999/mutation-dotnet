using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集を schemata で実行してよいかの検査。拒否の最終判断は通常の SDK ビルド</summary>
/// <remarks>
/// 編集ごとに compilation 全体へ全 analyzer をかけず、Error になり得る診断だけを編集の及ぶ範囲で調べる
/// 範囲の決め方は <see cref="AdmissionReach"/> と <see cref="EditScope"/> による
/// </remarks>
internal sealed partial class SourceAdmission : IDisposable
{
    private readonly GeneratorExecution.GeneratorLoadContext context = new();
    private readonly CSharpCompilation ordinary;
    private readonly ImmutableArray<DiagnosticAnalyzer> analyzers = [];
    private readonly CompilationWithAnalyzersOptions? options;
    private readonly EditedGeneratorInputs? generatorInputs;
    private readonly bool needsSdk;
    private int analyzerFailed;

    /// <summary>対象の analyzer と generator を読み込んだ検査</summary>
    /// <param name="target">元の compilation とコンパイラ引数</param>
    /// <param name="cancellation">取り消しの要求</param>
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

    /// <summary>読み込みか analyzer の実行に失敗し、以後の検査を信頼できないか</summary>
    private bool Failed => needsSdk || Volatile.Read(ref analyzerFailed) != 0;

    /// <summary>単体編集を SDK ビルドへ回すべきか</summary>
    /// <remarks>元版の全体検査を最初の呼び出しで始め、編集ごとの範囲検査と並行させる。元版が SDK と一致しなければ全て回す</remarks>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>SDK ビルドへ回すなら真</returns>
    internal async ValueTask<bool> RequiresSourceAsync(SyntaxTree original, SyntaxTree edited, CancellationToken cancellation)
    {
        if (Failed || generatorInputs?.RequiresSource(original, edited, cancellation) == true) return true;
        var reached = reach ??= AdmissionReach.ComputeAsync(ordinary, analyzers, options, cancellation);
        var baseline = baselineRejected ??= Task.Run(async () => await RejectedAsync(ordinary, (await reached.ConfigureAwait(false)).Checked, cancellation).ConfigureAwait(false), cancellation);
        var rejected = await RejectsEditAsync(original, edited, await reached.ConfigureAwait(false), cancellation).ConfigureAwait(false);
        return rejected || await baseline.ConfigureAwait(false) || Failed;
    }

    /// <summary>compilation 全体に analyzer をかけた検査</summary>
    /// <param name="compilation">調べる compilation</param>
    /// <param name="selected">かける analyzer と抑止器</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>抑止されない Error か analyzer の例外があれば真</returns>
    private async Task<bool> RejectedAsync(CSharpCompilation compilation, ImmutableArray<DiagnosticAnalyzer> selected, CancellationToken cancellation)
    {
        var diagnostics = selected.IsEmpty
            ? compilation.GetDiagnostics(cancellation)
            : await compilation.WithAnalyzers(selected, options!).GetAllDiagnosticsAsync(cancellation).ConfigureAwait(false);
        return Rejects(diagnostics);
    }

    /// <summary>診断の中にビルドを失敗させるものがあるか</summary>
    private bool Rejects(IEnumerable<Diagnostic> diagnostics) =>
        Volatile.Read(ref analyzerFailed) != 0 || diagnostics.Any(d => !d.IsSuppressed && (d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "AD0002"));

    /// <inheritdoc />
    public void Dispose() => context.Unload();
}
