namespace Mutation.Domain;

/// <summary>変異を一件も作らないと決まる対象の判定(build の前に MSBuild の評価が示す Compile item を基に実施)</summary>
/// <remarks>
/// 評価は build の途中で target が足す Compile item を見ないので判定は対象を残す側に倒す方針
/// 変更行の部分集合では対象の置き場の下にある `.cs` の変更も対象を残す理由の一つ(評価に現れない場合も同様)
/// `--mutate` の照合は変異の生成と同じ <see cref="MutationScope.Includes"/> を対象の置き場からの相対 path に掛ける方式
/// </remarks>
public static class BuildScope
{
    /// <summary>対象を build しない理由(残すなら不在)</summary>
    /// <param name="projectPath">対象 project の csproj の絶対 path</param>
    /// <param name="compileItems">
    /// 評価が示す対象の Compile item の絶対 path(評価できなかったなら不在)
    /// 不在なら対象を残す判定
    /// </param>
    /// <param name="changedLinesOnly">変更行の部分集合を求める走行の基点から変わった file(その走行でなければ不在)</param>
    /// <param name="scope">`--mutate` の範囲(指定しなければ不在)</param>
    /// <returns>変異を一件も作らないと決まるならその理由</returns>
    public static UnbuiltReason? Exclusion(
        string projectPath,
        IReadOnlyList<string>? compileItems,
        ChangedLines? changedLinesOnly,
        MutationScope? scope
    )
    {
        if (compileItems is null)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(projectPath) ?? "";
        if (changedLinesOnly is { } changes && !ChangesSource(changes, compileItems, directory))
        {
            return new UnbuiltReason.NoChangedSource();
        }

        if (
            scope is not null
            && !compileItems.Any(item => scope.Includes(Path.GetRelativePath(directory, item)))
        )
        {
            return new UnbuiltReason.OutsideMutateScope();
        }

        return null;
    }

    /// <summary>消えていない変更 file のどれかが対象の Compile item か対象の置き場の下にある `.cs` に該当するかの判定</summary>
    private static bool ChangesSource(
        ChangedLines changes,
        IReadOnlyList<string> compileItems,
        string directory
    )
    {
        var sources = compileItems.ToHashSet(StringComparer.Ordinal);
        var prefix = directory + Path.DirectorySeparatorChar;
        return changes.Files.Any(path =>
            !changes.Deleted.Contains(path)
            && (
                sources.Contains(path)
                || (
                    path.StartsWith(prefix, StringComparison.Ordinal)
                    && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                )
            )
        );
    }
}
