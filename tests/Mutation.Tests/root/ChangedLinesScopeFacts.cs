using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class ChangedLinesGateFacts
{
    /// <summary>テストだけの変更が、影響なしにならず対象の全範囲を選び、明示した変更行の部分集合では広げずにテストの変更を未分析として報告に残すこと</summary>
    [Test, Category(Tiers.Medium)]
    public async Task A_test_only_change_selects_the_whole_scope_and_the_explicit_subset_reports_it_unanalysed()
    {
        var repo = CreateRepository();
        await WriteFixtureAsync(repo);
        var baseRef = repo.CommitAll();
        await File.AppendAllTextAsync(
            repo.PathOf("src/Fixture.Target.Tests/CalculatorTests.cs"),
            "\n// a test changed\n"
        );
        var options = new RunRequest(
            [FixtureTarget(repo)],
            new MutationSelection([], baseRef, false, [], []),
            new ExecutionSettings(2, false, false, false),
            repo.PathOf("out/test-only"),
            false
        );

        var whole = await RunAsync(options);
        var subset = await RunAsync(
            options with
            {
                Selection = options.Selection with { ChangedLinesOnly = true },
                OutputDirectory = repo.PathOf("out/test-only-lines"),
            }
        );

        await Assert.That(whole.Failures).IsEmpty();
        await Assert.That(subset.Failures).IsEmpty();
        var selected = whole.Completed.Single();
        await Assert.That(selected.Selection!.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(RelationNames(selected.Selection.Reasons))
            .IsEquivalentTo(["test-changed"]);
        await Assert.That(selected.Mutants.Any(m => m.Span.Line == 9)).IsTrue();
        var narrowed = subset.Completed.Single();
        await Assert.That(narrowed.Selection!.Scope is SelectionScope.ExplicitSubset).IsTrue();
        await Assert.That(narrowed.Mutants).IsEmpty();
        await Assert
            .That(RelationNames(narrowed.Selection.Unanalysed))
            .IsEquivalentTo(["test-changed"]);
    }

    /// <summary>関係が不明な未追跡ファイル、build 設定、削除がそれぞれ対象の全範囲を選ぶこと</summary>
    [Test, Category(Tiers.Medium)]
    public async Task Unknown_inputs_configuration_and_removed_files_select_the_whole_scope()
    {
        var repo = CreateRepository();
        await WriteFixtureAsync(repo);
        await repo.WriteAsync(
            "src/Fixture.Target/Spare.cs",
            "namespace Fixture.Target;\n\ninternal static class Spare\n{\n}\n"
        );
        var baseRef = repo.CommitAll();
        var options = new RunRequest(
            [FixtureTarget(repo)],
            new MutationSelection([], baseRef, false, [], []),
            new ExecutionSettings(2, false, false, false),
            repo.PathOf("out/unknown"),
            false
        );

        await repo.WriteAsync("docs/guide.md", "documentation only\n");
        var unknown = (await RunAsync(options)).Completed.Single();
        File.Delete(repo.PathOf("docs/guide.md"));

        var props = repo.PathOf("src/Directory.Build.props");
        await File.WriteAllTextAsync(
            props,
            (await File.ReadAllTextAsync(props)).Replace(
                "<PropertyGroup>",
                "<!-- configuration changed -->\n  <PropertyGroup>",
                StringComparison.Ordinal
            )
        );
        var configured = (
            await RunAsync(options with { OutputDirectory = repo.PathOf("out/configured") })
        ).Completed.Single();

        File.Delete(repo.PathOf("src/Fixture.Target/Spare.cs"));
        var removed = (
            await RunAsync(options with { OutputDirectory = repo.PathOf("out/removed") })
        ).Completed.Single();

        await Assert.That(unknown.Selection!.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert.That(unknown.Mutants.Any(m => m.Span.Line == 9)).IsTrue();
        await Assert
            .That(RelationNames(unknown.Selection.Reasons))
            .IsEquivalentTo(["unknown-input"]);
        await Assert.That(configured.Selection!.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(RelationNames(configured.Selection.Reasons))
            .IsEquivalentTo(["config-changed"]);
        await Assert.That(configured.Mutants.Any(m => m.Span.Line == 9)).IsTrue();
        await Assert.That(removed.Selection!.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(RelationNames(removed.Selection.Reasons))
            .IsEquivalentTo(["config-changed", "file-removed"]);
    }

    /// <summary>対象が参照する project のソースの変更が、対象のソースが変わらなくても、対象の全範囲を選び、変更行の部分集合では対象を build せずに未分析に残すこと</summary>
    /// <remarks>build しない対象は参照先の入力を読めないので、参照先の変更を関係不明として残す</remarks>
    [Test, Category(Tiers.Medium)]
    public async Task A_change_in_a_referenced_project_selects_the_whole_scope_and_is_left_unanalysed_by_the_subset()
    {
        var repo = CreateRepository();
        await WriteFixtureAsync(repo);
        await repo.WriteAsync(
            "src/Fixture.Lib/Fixture.Lib.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n"
        );
        await repo.WriteAsync(
            "src/Fixture.Lib/Lib.cs",
            "namespace Fixture.Lib;\n\npublic static class Lib\n{\n    public const int Offset = 1;\n}\n"
        );
        await repo.WriteAsync(
            "src/Fixture.Target/Fixture.Target.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Fixture.Lib/Fixture.Lib.csproj\" />\n  </ItemGroup>\n</Project>\n"
        );
        var baseRef = repo.CommitAll();
        await File.AppendAllTextAsync(
            repo.PathOf("src/Fixture.Lib/Lib.cs"),
            "\n// the library changed\n"
        );
        var options = new RunRequest(
            [FixtureTarget(repo)],
            new MutationSelection([], baseRef, false, [], []),
            new ExecutionSettings(2, false, false, false),
            repo.PathOf("out/dependency"),
            false
        );

        var whole = (await RunAsync(options)).Completed.Single();
        var subset = (
            await RunAsync(
                options with
                {
                    Selection = options.Selection with { ChangedLinesOnly = true },
                    OutputDirectory = repo.PathOf("out/dependency-lines"),
                }
            )
        ).Completed.Single();

        await Assert.That(whole.Selection!.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(RelationNames(whole.Selection.Reasons))
            .IsEquivalentTo(["dependency-changed"]);
        await Assert.That(whole.Mutants.Any(m => m.Span.Line == 9)).IsTrue();
        await Assert.That(subset.Selection!.Scope is SelectionScope.ExplicitSubset).IsTrue();
        await Assert.That(subset.Mutants).IsEmpty();
        await Assert.That(subset.Unbuilt is UnbuiltReason.NoChangedSource).IsTrue();
        await Assert
            .That(RelationNames(subset.Selection.Unanalysed))
            .IsEquivalentTo(["unknown-input"]);
    }

    /// <summary>関係の名前の並び</summary>
    private static string[] RelationNames(IReadOnlyList<ImpactReason> reasons) =>
        [.. reasons.Select(reason => reason.Relation.Name).Order(StringComparer.Ordinal)];
}
