namespace Mutation.Domain;

/// <summary>build の前に、MSBuild の評価が示す Compile item から、変異を一件も作らないと決まる対象の判定</summary>
/// <remarks>
/// 評価は build の途中で target が足す Compile item を見ないので、判定は対象を残す側に倒す
/// 変更行の部分集合では、対象の置き場の下の `.cs` の変更も、評価に現れなくても残す理由にする
/// `--mutate` の照合は、変異の生成と同じ <see cref="MutationScope.Includes"/> を対象の置き場からの相対 path に掛ける
/// </remarks>
public static class BuildScope
{
    /// <summary>対象を build しない理由。残すなら不在</summary>
    /// <param name="projectPath">対象 project の csproj の絶対 path</param>
    /// <param name="compileItems">評価が示す対象の Compile item の絶対 path。評価できなかったなら不在で、不在なら残す</param>
    /// <param name="changedLinesOnly">変更行の部分集合を求める走行の、基点から変わった file。その走行でなければ不在</param>
    /// <param name="scope">`--mutate` の範囲。指定しなければ不在</param>
    /// <returns>変異を一件も作らないと決まるなら、その理由</returns>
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

    /// <summary>消えていない変更 file のどれかが、対象の Compile item か対象の置き場の下の `.cs` か</summary>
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
