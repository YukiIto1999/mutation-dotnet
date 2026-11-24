using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>実コンパイルの設定から source generator に公開する値</summary>
/// <param name="configs">Roslyn が適用順を解決した設定集合</param>
internal sealed class GeneratorOptions(AnalyzerConfigSet configs) : AnalyzerConfigOptionsProvider
{
    /// <inheritdoc />
    public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(configs.GlobalConfigOptions.AnalyzerOptions);

    /// <inheritdoc />
    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => ForPath(tree.FilePath);

    /// <inheritdoc />
    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => ForPath(textFile.Path);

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
    private Options ForPath(string path) => new(configs.GetOptionsForSourcePath(path).AnalyzerOptions);

    /// <summary>generator が参照できる読み取り専用の設定</summary>
    /// <param name="values">Roslyn が解決したキーと値の対応</param>
    private sealed class Options(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
    {
        /// <inheritdoc />
        public override IEnumerable<string> Keys => values.Keys;

        /// <inheritdoc />
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
