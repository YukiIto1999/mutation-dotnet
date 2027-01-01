using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>変更の影響の検査に使うもの(build graph が示す入力と変えたファイルの変更)</summary>
/// <remarks>build graph が示す入力は対象一件・対にしたテスト一件・参照する project 一件で組み立てたもの</remarks>
internal static class ChangeImpactFixture
{
    /// <summary>対象の project の directory</summary>
    public static readonly string TargetDirectory = Path.GetFullPath("/repo/src/Target");

    /// <summary>テスト project の directory</summary>
    public static readonly string TestDirectory = Path.GetFullPath("/repo/tests/Target.Tests");

    /// <summary>参照する project の directory</summary>
    public static readonly string LibraryDirectory = Path.GetFullPath("/repo/src/Library");

    /// <summary>対象とテストと参照する project の入力</summary>
    public static readonly TargetGraph Graph = new(
        new ProjectInputs(
            Path.Combine(TargetDirectory, "Target.csproj"),
            [Path.Combine(TargetDirectory, "A.cs"), Path.Combine(TargetDirectory, "B.cs")],
            [
                Path.Combine(
                    TargetDirectory,
                    "obj",
                    "Target.GeneratedMSBuildEditorConfig.editorconfig"
                ),
                Path.GetFullPath("/repo/lib/Native.dll"),
            ]
        ),
        new ProjectInputs(
            Path.Combine(TestDirectory, "Target.Tests.csproj"),
            [Path.Combine(TestDirectory, "ATests.cs")],
            []
        ),
        [
            new ProjectInputs(
                Path.Combine(LibraryDirectory, "Library.csproj"),
                [Path.Combine(LibraryDirectory, "L.cs")],
                []
            ),
        ],
        []
    );

    /// <summary>関係の名前の並び</summary>
    public static string[] Relations(IReadOnlyList<ImpactReason> reasons) =>
        [.. reasons.Select(reason => reason.Relation.Name).Order(StringComparer.Ordinal)];

    /// <summary>内容が変わったファイルの変更</summary>
    public static ChangedLines Changed(params string[] present) => ChangedWithDeleted(present);

    /// <summary>内容が変わったファイルと消えたファイルの変更</summary>
    public static ChangedLines ChangedWithDeleted(string[] present, params string[] deleted)
    {
        var ranges = new Dictionary<string, IReadOnlyList<LineRange>>(StringComparer.Ordinal);
        foreach (var path in present)
        {
            ranges[path] = [new LineRange(1, 1)];
        }

        foreach (var path in deleted)
        {
            ranges[path] = [];
        }

        return new ChangedLines(ranges, deleted.ToHashSet(StringComparer.Ordinal));
    }
}
