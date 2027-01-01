using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>写す root の外の祖先 directory から build が暗黙に読む設定の照合</summary>
/// <remarks>
/// 祖先の設定は写さないので同じ build と言えるのは元と作業領域の build が同じ file を読む場合だけ
/// root に置いた設定で探索が終わるものは外側に何があっても読まれないので比較の対象外
/// 別の作業木の中に置いた作業木や clone はこれに当たる例
/// </remarks>
internal static class AncestorInputs
{
    /// <summary>project の祖先 directory から MSBuild・NuGet・SDK の選択・analyzer の設定が暗黙に読む file の名前</summary>
    private static readonly string[] Names =
    [
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Build.rsp",
        "Directory.Packages.props",
        "Directory.Solution.props",
        "Directory.Solution.targets",
        "global.json",
        "nuget.config",
        ".editorconfig",
        ".globalconfig",
    ];

    /// <summary>元の root の祖先と作業 directory の祖先から読む file の食い違い(一致すれば不在)</summary>
    /// <param name="roots">元の root の実在の絶対 path</param>
    /// <param name="scratch">作業 directory の実在の絶対 path</param>
    /// <returns>食い違いの失敗か不在</returns>
    public static ReferenceFailure? Mismatch(IReadOnlyList<string> roots, string scratch)
    {
        try
        {
            var differing = roots
                .SelectMany(root => Differing(root, scratch))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            return differing.Length == 0
                ? null
                : new ReferenceFailure(
                    "roots",
                    $"root の外の祖先 directory の build 入力が元と作業領域で異なる。root の直下の同じ file で探索を終わらせるか (.editorconfig は root = true)、必要な設定を root の中へ移す: {string.Join(", ", differing)}"
                );
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ReferenceFailure(
                "roots",
                $"祖先 directory の build 入力を確かめられない: {error.Message}"
            );
        }
    }

    /// <summary>一つの root の build が元と作業領域の片方でだけ読む祖先の file</summary>
    private static HashSet<string> Differing(string root, string scratch)
    {
        var read = Names
            .Where(name => !EndsSearch(root, name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var differing = InputsAbove(root, read);
        differing.SymmetricExceptWith(InputsAbove(scratch, read));
        return differing;
    }

    /// <summary>directory の祖先の直下にあって名前が合う file の絶対 path</summary>
    private static HashSet<string> InputsAbove(string directory, HashSet<string> names)
    {
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        for (
            var current = Path.GetDirectoryName(directory);
            current is not null;
            current = Path.GetDirectoryName(current)
        )
        {
            if (Directory.Exists(current))
            {
                inputs.UnionWith(
                    Directory
                        .EnumerateFiles(current)
                        .Where(file => names.Contains(Path.GetFileName(file)))
                );
            }
        }

        return inputs;
    }

    /// <summary>root 直下の file がその名前の設定を探す範囲を root の中で終わらせるかの判定</summary>
    private static bool EndsSearch(string root, string name)
    {
        var file = Path.Combine(root, name);
        return File.Exists(file)
            && name switch
            {
                // 祖先の全てを重ねて読む方式
                "nuget.config" or ".globalconfig" => false,
                ".editorconfig" => IsTopmost(file),
                _ => !MayImportOuter(File.ReadAllText(file), name),
            };
    }

    /// <summary>editorconfig が最初の区画より前で `root = true` と宣言するかの判定</summary>
    private static bool IsTopmost(string file) =>
        File.ReadLines(file)
            .Select(line => line.Trim())
            .TakeWhile(line => !line.StartsWith('['))
            .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .Any(pair =>
                pair is [var key, var value]
                && key.Equals("root", StringComparison.OrdinalIgnoreCase)
                && value.Equals("true", StringComparison.OrdinalIgnoreCase)
            );

    /// <summary>最も近い一つだけが読まれる file が同じ名前の外側の file を自分で取り込み得るかの判定</summary>
    /// <remarks>
    /// 取り込む file を指すために書く必要があるのは上へ探す関数か自分の名前
    /// 応答 file も `@` に続けて別の応答 file を取り込み可能
    /// 式は評価しないので注釈の中の名前も取り込みとみなす判定
    /// </remarks>
    private static bool MayImportOuter(string text, string name) =>
        text.Contains("FileAbove", StringComparison.OrdinalIgnoreCase)
        || text.Contains("MSBuildThisFile)", StringComparison.OrdinalIgnoreCase)
        || text.Contains(name, StringComparison.OrdinalIgnoreCase);
}
