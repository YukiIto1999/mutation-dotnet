using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>実コンパイルの設定から source generator に公開する値</summary>
internal sealed class GeneratorOptions : AnalyzerConfigOptionsProvider
{
    private readonly ConcurrentDictionary<string, Options> paths = new(StringComparer.Ordinal);
    private readonly AnalyzerConfigSet configs;
    private readonly Options global;

    /// <summary>一回のコンパイルに閉じた文書別の設定</summary>
    /// <param name="configs">Roslyn が適用順を解決した設定集合</param>
    private GeneratorOptions(AnalyzerConfigSet configs)
    {
        this.configs = configs;
        global = new Options(configs.GlobalConfigOptions);
        DiagnosticOptions = new DiagnosticSettings(this);
    }

    /// <inheritdoc />
    public override AnalyzerConfigOptions GlobalOptions => global;

    /// <summary>コンパイラと analyzer が文書別に読む診断の重大度</summary>
    internal SyntaxTreeOptionsProvider DiagnosticOptions { get; }

    private sealed class DiagnosticSettings(GeneratorOptions owner) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(
            SyntaxTree tree,
            CancellationToken cancellationToken
        )
        {
            if (
                owner.ForPath(tree.FilePath).TryGetValue("generated_code", out var value)
                && bool.TryParse(value, out var generated)
            )
            {
                return generated ? GeneratedKind.MarkedGenerated : GeneratedKind.NotGenerated;
            }
            return GeneratedKind.Unknown;
        }

        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity
        ) =>
            owner.ForPath(tree.FilePath).Result.TreeOptions.TryGetValue(diagnosticId, out severity);

        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity
        ) => owner.global.Result.TreeOptions.TryGetValue(diagnosticId, out severity);
    }

    /// <inheritdoc />
    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => ForPath(tree.FilePath);

    /// <inheritdoc />
    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
        ForPath(textFile.Path);

    /// <summary>compiler に渡された構成ファイルの解決</summary>
    /// <param name="paths">実際の csc 呼び出しに記録された構成ファイルの絶対パス</param>
    /// <returns>構成が指定された場合の generator 用の設定</returns>
    public static GeneratorOptions? Read(ImmutableArray<string> paths)
    {
        if (paths.IsDefaultOrEmpty)
        {
            return null;
        }
        var parsed = new AnalyzerConfig[paths.Length];
        for (var index = 0; index < paths.Length; index++)
        {
            var path = paths[index];
            using var file = File.OpenRead(path);
            parsed[index] = AnalyzerConfig.Parse(SourceText.From(file), path);
        }
        return new GeneratorOptions(AnalyzerConfigSet.Create(parsed));
    }

    /// <summary>入力ファイル固有の設定</summary>
    /// <param name="path">compiler に指定された入力ファイルのパス</param>
    /// <returns>一致するセクションが与える値</returns>
    private Options ForPath(string path) =>
        paths.GetOrAdd(
            path,
            static (p, source) => new Options(source.GetOptionsForSourcePath(p)),
            configs
        );

    /// <summary>generator が参照できる読み取り専用の設定</summary>
    /// <param name="values">Roslyn が解決したキーと値の対応</param>
    private sealed class Options(AnalyzerConfigOptionsResult values) : AnalyzerConfigOptions
    {
        internal AnalyzerConfigOptionsResult Result { get; } = values;

        /// <inheritdoc />
        public override IEnumerable<string> Keys => Result.AnalyzerOptions.Keys;

        /// <inheritdoc />
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            Result.AnalyzerOptions.TryGetValue(key, out value);
    }
}
