using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>対象の csc の引数が読み込む analyzer、抑止器、generator と、analyzer に渡す設定</summary>
/// <remarks>この file は compiler の検査器の project にも compile され、CLI の候補の振り分けと検査器が同じ読み込み方を使う</remarks>
/// <param name="Analyzers">抑止器を含む analyzer。analyzer の実行を省く引数では空</param>
/// <param name="Generators">source generator</param>
/// <param name="Options">追加 file と analyzer config</param>
/// <param name="Failure">csc と同じ組を読み込めなかった理由。読み込めれば不在</param>
internal sealed record TargetAnalyzers(
    ImmutableArray<DiagnosticAnalyzer> Analyzers,
    ImmutableArray<ISourceGenerator> Generators,
    AnalyzerOptions Options,
    string? Failure
)
{
    /// <summary>csc の引数の analyzer 参照の読み込み</summary>
    /// <remarks>analyzer の実行を省く引数では、csc と同じく analyzer も抑止器も読まない。一つでも読めない参照があれば、csc と同じ診断を言えないので失敗にする</remarks>
    /// <param name="arguments">記録された csc の引数の解析結果</param>
    /// <param name="config">引数の analyzer config を読んだ設定。無ければ不在</param>
    /// <param name="context">analyzer の assembly を読み込む load context</param>
    /// <returns>読み込んだ組</returns>
    internal static TargetAnalyzers Load(CSharpCommandLineArguments arguments, AnalyzerConfigOptionsProvider? config, GeneratorExecution.GeneratorLoadContext context)
    {
        var files = arguments.AdditionalFiles.Select(file => (AdditionalText)new GeneratorExecution.FileAdditionalText(file.Path)).ToImmutableArray();
        var options = config is null ? new AnalyzerOptions(files) : new AnalyzerOptions(files, config);
        if (arguments.AnalyzerReferences.IsDefaultOrEmpty)
        {
            return new TargetAnalyzers([], [], options, null);
        }

        try
        {
            return Resolve(arguments, options, new GeneratorExecution.PathAnalyzerAssemblyLoader(context));
        }
        catch (Exception failure) when (failure is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return new TargetAnalyzers([], [], options, $"analyzer を読めない: {failure.Message}");
        }
    }

    /// <summary>参照ごとの analyzer と generator の取り出し</summary>
    private static TargetAnalyzers Resolve(CSharpCommandLineArguments arguments, AnalyzerOptions options, IAnalyzerAssemblyLoader loader)
    {
        var references = arguments.ResolveAnalyzerReferences(loader).ToArray();
        if (references.Length != arguments.AnalyzerReferences.Length)
        {
            return new TargetAnalyzers([], [], options, "analyzer 参照の一部を解決できない");
        }

        var analyzers = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
        var generators = ImmutableArray.CreateBuilder<ISourceGenerator>();
        string? failure = null;
        void Observe(object? sender, AnalyzerLoadFailureEventArgs loadFailure)
        {
            if (loadFailure.ErrorCode != AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers)
            {
                failure ??= $"analyzer を読めない: {loadFailure.Message}";
            }
        }

        foreach (var reference in references)
        {
            if (reference is not AnalyzerFileReference file)
            {
                return new TargetAnalyzers([], [], options, $"analyzer を読めない: {reference.Display}");
            }

            file.AnalyzerLoadFailed += Observe;
            if (!arguments.SkipAnalyzers)
            {
                analyzers.AddRange(file.GetAnalyzers(LanguageNames.CSharp));
            }

            generators.AddRange(file.GetGenerators(LanguageNames.CSharp));
            file.AnalyzerLoadFailed -= Observe;
        }

        return new TargetAnalyzers(analyzers.ToImmutable(), generators.ToImmutable(), options, failure);
    }
}
