using Mutation.Infrastructure.Snapshot;

namespace Mutation.Tests;

/// <summary>完全一致短絡の判定と再構築の検査が共に使う、保存の内容</summary>
internal static class SnapshotDocuments
{
    /// <summary>一つのファイルに、検出と生存の変異を一件ずつ持つ保存の内容</summary>
    public static SnapshotDocument Document() =>
        new(
            CompilationFingerprint: null,
            Tests: [new SnapshotTest("t-0", "t0", 1)],
            Saved(
                (
                    "a.cs",
                    [
                        new SnapshotMutant(
                            "op",
                            1,
                            1,
                            1,
                            5,
                            "a - b",
                            "Killed",
                            "t1",
                            "a + b",
                            false,
                            [0]
                        ),
                        new SnapshotMutant(
                            "op",
                            2,
                            1,
                            2,
                            5,
                            "a * b",
                            "Survived",
                            null,
                            "a + b",
                            false,
                            [0]
                        ),
                    ]
                )
            )
        );

    /// <summary>file ごとの、保存した変異の並び</summary>
    public static Dictionary<string, IReadOnlyList<SnapshotMutant>> Saved(
        params (string Path, SnapshotMutant[] Mutants)[] files
    ) =>
        files.ToDictionary(
            file => file.Path,
            IReadOnlyList<SnapshotMutant> (file) => file.Mutants,
            StringComparer.Ordinal
        );
}
