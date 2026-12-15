using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>変異対象 project のコンパイル入力一式</summary>
/// <param name="Arguments">binlog から回収した csc 引数の解析結果</param>
/// <param name="OriginalCompilation">生成コード込みで元ソースを束ねたコンパイル</param>
/// <param name="SourceTrees">変異対象となる手書きソースの構文木</param>
/// <param name="ParseOptions">対象と同じ言語設定の構文解析設定</param>
/// <param name="OriginalOutputPath">dotnet build が出力した元 assembly の path</param>
public sealed record LoadedTarget(
    CSharpCommandLineArguments Arguments,
    CSharpCompilation OriginalCompilation,
    IReadOnlyList<SyntaxTree> SourceTrees,
    CSharpParseOptions ParseOptions,
    string OriginalOutputPath
)
{
    /// <summary>個別テストや初期化への帰属を必要としない全件走査の指定</summary>
    internal bool AggregateCoverageOnly { get; init; }
}
