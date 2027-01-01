namespace Mutation.Infrastructure.Msbuild;

/// <summary>一回の build の binlog に記録された compile と project の評価</summary>
/// <param name="Compilations">
/// project の評価ごとの compile
/// 同じ project の target framework ごとに別の要素
/// </param>
/// <param name="Frameworks">build が評価した target framework を project の絶対 path ごとにまとめた集合</param>
/// <param name="References">評価が ProjectReference に並べた project の絶対 path を参照元の project の絶対 path ごとにまとめた集合</param>
internal sealed record RecordedBuild(
    IReadOnlyList<RecordedCompilation> Compilations,
    IReadOnlyDictionary<string, IReadOnlySet<string>> Frameworks,
    IReadOnlyDictionary<string, IReadOnlySet<string>> References
)
{
    /// <summary>project や compiler の出力の絶対 path を照合する比較器</summary>
    internal static StringComparer Paths { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
