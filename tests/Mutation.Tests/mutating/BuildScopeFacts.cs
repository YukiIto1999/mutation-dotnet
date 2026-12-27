using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>build の前に、評価が示す Compile item から変異を一件も作らない対象を外す判定の検査</summary>
/// <remarks>対象は置き場の下の一件と、置き場の外から linked source として読む一件を Compile item に持つ</remarks>
public sealed class BuildScopeFacts
{
    /// <summary>対象の project の directory</summary>
    private static readonly string TargetDirectory = Path.GetFullPath("/repo/src/Target");

    /// <summary>対象の project file</summary>
    private static readonly string Project = Path.Combine(TargetDirectory, "Target.csproj");

    /// <summary>置き場の外から読む linked source</summary>
    private static readonly string Linked = Path.GetFullPath("/repo/shared/Linked.cs");

    /// <summary>評価が示す対象の Compile item</summary>
    private static readonly string[] CompileItems = [Path.Combine(TargetDirectory, "A.cs"), Linked];

    /// <summary>置き場の外にある linked source の変更が、対象を残すこと</summary>
    [Test]
    public async Task A_changed_linked_source_keeps_the_target()
    {
        await Assert
            .That(BuildScope.Exclusion(Project, CompileItems, Changed([Linked]), null))
            .IsNull();
    }

    /// <summary>評価に現れない、置き場の下の新しい `.cs` の変更が、対象を残すこと</summary>
    [Test]
    public async Task A_new_source_under_the_project_directory_keeps_the_target_even_when_the_evaluation_missed_it()
    {
        var added = Path.Combine(TargetDirectory, "sub", "New.cs");

        await Assert
            .That(BuildScope.Exclusion(Project, CompileItems, Changed([added]), null))
            .IsNull();
    }

    /// <summary>消えた Compile item だけの変更が、変更行を持つ source を残さないので対象を外すこと</summary>
    [Test]
    public async Task Only_a_removed_source_excludes_the_target()
    {
        var reason = BuildScope.Exclusion(
            Project,
            CompileItems,
            Changed([], Path.Combine(TargetDirectory, "A.cs")),
            null
        );

        await Assert.That(reason is UnbuiltReason.NoChangedSource).IsTrue();
    }

    /// <summary>置き場の外の共有の入力と、置き場の下の `.cs` 以外の変更が、対象を外すこと</summary>
    /// <param name="path">変えたファイルの絶対 path</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("/repo/Directory.Build.props")]
    [Arguments("/repo/src/Other/Other.cs")]
    [Arguments("/repo/src/Target/Target.csproj")]
    [Arguments("/repo/src/TargetSibling/A.cs")]
    public async Task A_change_outside_the_compile_items_and_the_project_sources_excludes_the_target(
        string path
    )
    {
        var reason = BuildScope.Exclusion(
            Project,
            CompileItems,
            Changed([Path.GetFullPath(path)]),
            null
        );

        await Assert.That(reason is UnbuiltReason.NoChangedSource).IsTrue();
    }

    /// <summary>評価できなかった対象は、変更にも `--mutate` にも当たらなくても残ること</summary>
    [Test]
    public async Task A_target_that_could_not_be_evaluated_is_kept()
    {
        var reason = BuildScope.Exclusion(
            Project,
            null,
            Changed([Path.GetFullPath("/repo/README.md")]),
            MutationScope.FromPatterns(["!**/*.cs"])
        );

        await Assert.That(reason).IsNull();
    }

    /// <summary>`!` の除外で全ての Compile item が範囲の外になる `--mutate` が、対象を外すこと</summary>
    [Test]
    public async Task A_mutate_scope_that_excludes_every_compile_item_excludes_the_target()
    {
        var scope = MutationScope.FromPatterns(["**/*.cs", "!A.cs", "!../../shared/**"]);

        await Assert
            .That(
                BuildScope.Exclusion(Project, CompileItems, null, scope)
                    is UnbuiltReason.OutsideMutateScope
            )
            .IsTrue();
    }

    /// <summary>一件でも Compile item を範囲に残す `--mutate` が、対象を残すこと</summary>
    [Test]
    public async Task A_mutate_scope_that_keeps_one_compile_item_keeps_the_target()
    {
        await Assert
            .That(
                BuildScope.Exclusion(
                    Project,
                    CompileItems,
                    null,
                    MutationScope.FromPatterns(["**/*.cs", "!A.cs"])
                )
            )
            .IsNull();
    }

    /// <summary>変更行の部分集合と `--mutate` を併せた走行は、両方の条件を満たす対象だけを残すこと</summary>
    [Test]
    public async Task Combining_changed_lines_and_mutate_keeps_only_targets_that_satisfy_both()
    {
        var changed = Changed([Path.Combine(TargetDirectory, "A.cs")]);

        await Assert
            .That(
                BuildScope.Exclusion(
                    Project,
                    CompileItems,
                    changed,
                    MutationScope.FromPatterns(["A.cs"])
                )
            )
            .IsNull();
        await Assert
            .That(
                BuildScope.Exclusion(
                    Project,
                    CompileItems,
                    changed,
                    MutationScope.FromPatterns(["Missing.cs"])
                ) is UnbuiltReason.OutsideMutateScope
            )
            .IsTrue();
        await Assert
            .That(
                BuildScope.Exclusion(
                    Project,
                    CompileItems,
                    Changed([Path.GetFullPath("/repo/README.md")]),
                    MutationScope.FromPatterns(["A.cs"])
                ) is UnbuiltReason.NoChangedSource
            )
            .IsTrue();
    }

    /// <summary>内容が変わったファイルと、消えたファイルの変更</summary>
    private static ChangedLines Changed(string[] present, params string[] deleted)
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
