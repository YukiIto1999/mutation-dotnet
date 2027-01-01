using Mutation.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog に記録された一つの project 評価の compile とその評価が示す出力</summary>
/// <param name="Invocation">記録された csc 呼び出し</param>
/// <param name="TargetFramework">
/// compile した評価の target framework
/// SDK 形式でなければ TargetFrameworkVersion(どちらも無ければ空)
/// </param>
/// <param name="TargetPath">評価が示す実行時の出力 assembly の絶対 path(評価の記録に無ければ不在)</param>
/// <param name="TargetRefPath">
/// 評価が示す参照 assembly の絶対 path
/// 参照 assembly を作らない評価か記録が無ければ不在
/// </param>
public sealed record RecordedCompilation(
    CscInvocation Invocation,
    string TargetFramework,
    string? TargetPath,
    string? TargetRefPath
)
{
    /// <summary>記録された csc の実行 file の path(command line に無ければ不在)</summary>
    internal string? Compiler { get; init; }

    /// <summary>この評価で起動できるテスト基盤</summary>
    internal NativeRunner? TestRunner { get; init; }
}
