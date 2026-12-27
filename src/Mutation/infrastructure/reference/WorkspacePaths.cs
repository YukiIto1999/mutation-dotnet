using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>作業領域の path の安全の検査。symbolic link を辿った複写と、元の root と作業 directory の重なりを拒む</summary>
internal static class WorkspacePaths
{
    /// <summary>symbolic link を辿る段数の上限</summary>
    private const int MaxLinkDepth = 32;

    /// <summary>MSBuild、NuGet、SDK の選択、analyzer の設定が、project の祖先 directory から暗黙に読む file の名前</summary>
    private static readonly HashSet<string> AncestorInputNames = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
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
    };

    /// <summary>symbolic link を全て解いた実在の path。存在しない部分があれば不在</summary>
    /// <param name="path">解く path</param>
    /// <returns>実在の絶対 path か不在</returns>
    public static string? Real(string path) => Real(path, 0);

    /// <summary>path の全ての構成要素が symbolic link でない実在の path か</summary>
    /// <param name="path">確かめる path</param>
    /// <returns>実在し、link を含まなければ真</returns>
    public static bool IsPlain(string path) =>
        Real(path) is { } real && real == Trimmed(Path.GetFullPath(path));

    /// <summary>まだ存在しない作業 directory の、存在する祖先の link を解いた path</summary>
    /// <param name="path">作業 directory の path</param>
    /// <returns>実在する祖先を解いた絶対 path か、祖先を解けなければ不在</returns>
    public static string? RealPending(string path)
    {
        var full = Trimmed(Path.GetFullPath(path));
        var existing = full;
        while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } parent)
        {
            existing = parent;
        }

        return Real(existing) is { } real
            ? Path.GetFullPath(Path.GetRelativePath(existing, full), real)
            : null;
    }

    /// <summary>directory が別の path を含むか(同じ path も含む)</summary>
    /// <param name="directory">外側の directory の絶対 path</param>
    /// <param name="path">内側か確かめる絶対 path</param>
    /// <returns>含めば真</returns>
    public static bool Contains(string directory, string path)
    {
        var outer = Trimmed(directory);
        var inner = Trimmed(path);
        var prefix = outer.EndsWith(Path.DirectorySeparatorChar)
            ? outer
            : outer + Path.DirectorySeparatorChar;
        return inner == outer || inner.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary>元の root 群の祖先と作業 directory の祖先が暗黙に読む file の食い違い。一致すれば不在</summary>
    /// <remarks>root の外の祖先の file は複写しないので、作業領域の build が同じ file を読む場合だけ同じ build と言える</remarks>
    /// <param name="roots">元の root の実在の絶対 path</param>
    /// <param name="scratch">作業 directory の実在の絶対 path</param>
    /// <returns>食い違いの失敗か不在</returns>
    public static ReferenceFailure? AncestorInputMismatch(
        IReadOnlyList<string> roots,
        string scratch
    )
    {
        try
        {
            var original = roots
                .SelectMany(root => Ancestors(Path.GetDirectoryName(root)))
                .Distinct(StringComparer.Ordinal);
            var copied = Ancestors(scratch);
            var originalInputs = InputsIn(original);
            var copiedInputs = InputsIn(copied);
            if (originalInputs.SetEquals(copiedInputs))
            {
                return null;
            }

            var differing = originalInputs
                .Except(copiedInputs)
                .Concat(copiedInputs.Except(originalInputs))
                .Order(StringComparer.Ordinal);
            return new ReferenceFailure(
                "roots",
                $"root の外の祖先 directory の build 入力が元と作業領域で異なる。root を広げるか作業 directory を移す: {string.Join(", ", differing)}"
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

    /// <summary>末尾の区切りを除いた path</summary>
    /// <param name="path">絶対 path</param>
    /// <returns>root 以外は末尾の区切りを持たない path</returns>
    public static string Trimmed(string path) =>
        path != Path.GetPathRoot(path) ? path.TrimEnd(Path.DirectorySeparatorChar) : path;

    /// <summary>directory とその祖先の列。存在するものだけ</summary>
    private static IEnumerable<string> Ancestors(string? directory)
    {
        for (var current = directory; current is not null; current = Path.GetDirectoryName(current))
        {
            if (Directory.Exists(current))
            {
                yield return current;
            }
        }
    }

    /// <summary>directory 群の直下にある、暗黙に読まれる build 入力の絶対 path</summary>
    private static HashSet<string> InputsIn(IEnumerable<string> directories) =>
        directories
            .SelectMany(Directory.EnumerateFiles)
            .Where(file => AncestorInputNames.Contains(Path.GetFileName(file)))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>構成要素ごとの link の解決</summary>
    private static string? Real(string path, int depth)
    {
        var full = Trimmed(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (
            var part in full[root.Length..]
                .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
        )
        {
            var next = Path.Join(current, part);
            if (Resolve(next, depth) is not { } resolved)
            {
                return null;
            }

            current = resolved;
        }

        return current;
    }

    /// <summary>一つの構成要素の link の解決。link でなければそのまま、存在しなければ不在</summary>
    private static string? Resolve(string path, int depth)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (info.LinkTarget is null)
        {
            return info.Exists ? path : null;
        }

        if (depth >= MaxLinkDepth)
        {
            return null;
        }

        var target = Path.GetFullPath(info.LinkTarget, Path.GetDirectoryName(path)!);
        return Real(target, depth + 1);
    }
}
