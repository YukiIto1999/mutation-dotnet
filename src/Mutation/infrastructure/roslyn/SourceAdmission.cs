using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集が通常の build で拒否されるかの検査。csc と同じ analyzer、抑止器、診断の重さを使う</summary>
/// <remarks>
/// 編集ごとに compilation 全体へ全 analyzer をかけず、Error になり得る診断だけを編集の及ぶ範囲で調べる
/// 範囲の決め方は <see cref="AdmissionReach"/> と <see cref="EditScope"/> による
/// CLI では候補を schemata と単体の source のどちらで実行するかの振り分けに、compiler の検査器では記録された csc と同じ Roslyn の上での拒否の確定に使う。
/// この file 群は検査器の project にも compile される
/// </remarks>
internal sealed partial class SourceAdmission : IDisposable
{
    /// <summary>自分で analyzer を読み込んだときの load context。読み込み済みの組を受け取った検査では不在</summary>
    private readonly GeneratorExecution.GeneratorLoadContext? context;
    private readonly CSharpCompilation ordinary;
    private readonly ImmutableArray<DiagnosticAnalyzer> analyzers;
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
            var config = GeneratorOptions.Read(arguments.AnalyzerConfigPaths);
            ordinary = ordinary.WithOptions(ordinary.Options.WithSyntaxTreeOptionsProvider(config?.DiagnosticOptions));
            context = new GeneratorExecution.GeneratorLoadContext();
            var loaded = TargetAnalyzers.Load(arguments, config, context);
            needsSdk = loaded.Failure is not null;
            analyzers = loaded.Analyzers;
            options = Options(loaded);
            if (!needsSdk && loaded.Generators.Length != 0)
            {
                generatorInputs = new EditedGeneratorInputs(ordinary, target, loaded.Generators, loaded.Options.AdditionalFiles, config, cancellation);
            }
        }
        catch (Exception failure) when (failure is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            analyzers = [];
            needsSdk = true;
        }
    }

    /// <summary>読み込み済みの analyzer による、generator の出力を変えない編集の検査</summary>
    /// <remarks>generator の出力が変わるかは呼び出し側が確かめる</remarks>
    /// <param name="ordinary">csc と同じ設定と analyzer config の診断の設定を持つ、生成した source を含む元の compilation</param>
    /// <param name="loaded">対象の analyzer と設定</param>
    internal SourceAdmission(CSharpCompilation ordinary, TargetAnalyzers loaded)
    {
        this.ordinary = ordinary;
        needsSdk = loaded.Failure is not null;
        analyzers = loaded.Analyzers;
        options = Options(loaded);
    }

    /// <summary>analyzer の例外を記録し、抑止された診断を返さない実行の設定。analyzer が無ければ不在</summary>
    private CompilationWithAnalyzersOptions? Options(TargetAnalyzers loaded) =>
        loaded.Analyzers.IsEmpty
            ? null
            : new CompilationWithAnalyzersOptions(loaded.Options,
                onAnalyzerException: (_, _, _) => Volatile.Write(ref analyzerFailed, 1),
                concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false);

    /// <summary>読み込みか analyzer の実行に失敗し、以後の検査を信頼できないか</summary>
    private bool Failed => needsSdk || Volatile.Read(ref analyzerFailed) != 0;

    /// <summary>範囲の算出の、最初の呼び出しでの開始</summary>
    /// <returns>範囲ごとの analyzer</returns>
    private Task<AdmissionReach> ReachAsync(CancellationToken cancellation)
    {
        lock (starting)
        {
            return reach ??= AdmissionReach.ComputeAsync(ordinary, analyzers, options, cancellation);
        }
    }

    /// <summary>範囲の算出と元版の全体検査の、最初の呼び出しでの開始。元版の全体検査は編集ごとの範囲検査と並行させる</summary>
    /// <returns>範囲ごとの analyzer と、元版の全体検査の結果</returns>
    private (Task<AdmissionReach> Reached, Task<bool> Baseline) Start(CancellationToken cancellation)
    {
        lock (starting)
        {
            var reached = ReachAsync(cancellation);
            return (reached, baselineRejected ??= Task.Run(async () => await RejectedAsync(ordinary, (await reached.ConfigureAwait(false)).Checked, cancellation).ConfigureAwait(false), cancellation));
        }
    }

    /// <summary>元の compilation に、設定で重さを変えられない compiler の Error があるか</summary>
    /// <remarks>
    /// 解決できない型は、それを使う別の member の Error を compiler に黙らせるので、範囲の検査を信頼できない。
    /// analyzer の Error と警告から昇格した Error は他の場所の診断を消さない。範囲に入る編集は拒否と結論し、入らない編集の結論は変わらないので、ここでは調べない
    /// </remarks>
    private Task<bool> UnresolvedAsync(CancellationToken cancellation)
    {
        lock (starting)
        {
            return unresolved ??= Task.Run(() => ordinary.GetDiagnostics(cancellation).Any(d => d is { IsSuppressed: false, Severity: DiagnosticSeverity.Error, DefaultSeverity: DiagnosticSeverity.Error }), cancellation);
        }
    }

    /// <summary>compilation 全体に analyzer をかけた検査</summary>
    /// <param name="compilation">調べる compilation</param>
    /// <param name="selected">かける analyzer と抑止器</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>抑止されない Error か analyzer の例外があれば真</returns>
    private async Task<bool> RejectedAsync(CSharpCompilation compilation, ImmutableArray<DiagnosticAnalyzer> selected, CancellationToken cancellation) =>
        await RejectionAsync(compilation, selected, cancellation).ConfigureAwait(false) is not null || Volatile.Read(ref analyzerFailed) != 0;

    /// <summary>診断の中にビルドを失敗させるものがあるか</summary>
    private bool Rejects(IEnumerable<Diagnostic> diagnostics) =>
        Volatile.Read(ref analyzerFailed) != 0 || Failing(diagnostics) is not null;

    /// <summary>診断の中でビルドを失敗させる最初の一件。抑止されない Error か analyzer の例外</summary>
    private static Diagnostic? Failing(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.FirstOrDefault(d => !d.IsSuppressed && (d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "AD0002"));

    /// <inheritdoc />
    public void Dispose() => context?.Unload();
}
