namespace Mutation.Infrastructure.Reference;

/// <summary>
/// 作業領域の path の安全の検査
/// symbolic link を辿った複写の拒否
/// 元の root と作業 directory の重なりの拒否
/// </summary>
internal static class WorkspacePaths
{
    /// <summary>symbolic link を辿る段数の上限</summary>
    private const int MaxLinkDepth = 32;

    /// <summary>symbolic link を全て解いた実在の path(存在しない部分があれば不在)</summary>
    /// <param name="path">解く path</param>
    /// <returns>実在の絶対 path か不在</returns>
    public static string? Real(string path) => Real(path, 0);

    /// <summary>path の全ての構成要素が symbolic link でない実在の path か</summary>
    /// <param name="path">確かめる path</param>
    /// <returns>実在して link を含まなければ真</returns>
    public static bool IsPlain(string path) =>
        Real(path) is { } real && real == Trimmed(Path.GetFullPath(path));

    /// <summary>まだ存在しない作業 directory について存在する祖先の link を解いた path</summary>
    /// <param name="path">作業 directory の path</param>
    /// <returns>実在する祖先を解いた絶対 path(祖先を解けなければ不在)</returns>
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

    /// <summary>directory が別の path を含むかの判定(同じ path も範囲内)</summary>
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

    /// <summary>末尾の区切りを除いた path</summary>
    /// <param name="path">絶対 path</param>
    /// <returns>root 以外は末尾の区切りを持たない path</returns>
    public static string Trimmed(string path) =>
        path != Path.GetPathRoot(path) ? path.TrimEnd(Path.DirectorySeparatorChar) : path;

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

    /// <summary>一つの構成要素の link の解決(link でなければそのまま)(存在しなければ不在)</summary>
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
