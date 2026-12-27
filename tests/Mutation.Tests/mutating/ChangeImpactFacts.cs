using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.ChangeImpactFixture;

namespace Mutation.Tests;

/// <summary>基点から変わったファイルが対象の変異候補へ届く関係と、候補の範囲の選択の検査</summary>
public sealed class ChangeImpactFacts
{
    /// <summary>対象のソースの変更が、対象の全範囲を候補にし、変えたソースの未変更の呼び出し元を関係として残すこと</summary>
    [Test]
    public async Task A_production_change_selects_the_whole_production_scope_because_callers_cannot_be_selected()
    {
        var assessment = ChangeImpact.Select(
            Changed(Path.Combine(TargetDirectory, "A.cs")),
            Graph,
            changedLinesOnly: false
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert.That(assessment.Files).IsNull();
        await Assert
            .That(Relations(assessment.Selection.Reasons))
            .IsEquivalentTo(["callers-of-changed-production", "production-changed"]);
        await Assert.That(assessment.Selection.Unanalysed).IsEmpty();
    }

    /// <summary>関係の理由が、その関係に当たる全てのファイルを、変更の並びに依らない順で挙げること</summary>
    [Test]
    public async Task Each_reason_lists_every_file_of_its_relation_in_a_stable_order()
    {
        string[] sources =
        [
            Path.Combine(TargetDirectory, "A.cs"),
            Path.Combine(TargetDirectory, "B.cs"),
        ];

        var assessment = ChangeImpact.Select(
            Changed(sources[1], Path.Combine(TestDirectory, "ATests.cs"), sources[0]),
            Graph,
            changedLinesOnly: false
        );

        var production = assessment.Selection.Reasons.Single(reason =>
            reason.Relation is ImpactRelation.ProductionChanged
        );
        await Assert.That(production.Paths.SequenceEqual(sources)).IsTrue();
    }

    /// <summary>テストだけの変更が、影響なしにならず、対象の全範囲を候補にすること</summary>
    [Test]
    public async Task A_test_only_change_selects_the_whole_production_scope()
    {
        var assessment = ChangeImpact.Select(
            Changed(Path.Combine(TestDirectory, "ATests.cs")),
            Graph,
            changedLinesOnly: false
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert.That(assessment.Files).IsNull();
        await Assert.That(Relations(assessment.Selection.Reasons)).IsEquivalentTo(["test-changed"]);
    }

    /// <summary>build の設定と依存の版の変更が、対象とテストの project の directory の祖先にあっても、対象の全範囲を候補にすること</summary>
    /// <param name="path">変えたファイルの絶対 path</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("/repo/Directory.Build.props")]
    [Arguments("/repo/Directory.Packages.props")]
    [Arguments("/repo/global.json")]
    [Arguments("/repo/NuGet.Config")]
    [Arguments("/repo/src/Target/packages.lock.json")]
    [Arguments("/repo/.editorconfig")]
    [Arguments("/repo/src/Target/Target.csproj")]
    [Arguments("/repo/tests/Target.Tests/Target.Tests.csproj")]
    [Arguments("/repo/src/Library/Library.csproj")]
    [Arguments("/repo/lib/Native.dll")]
    [Arguments("/repo/src/Target/obj/Target.GeneratedMSBuildEditorConfig.editorconfig")]
    public async Task A_build_configuration_change_selects_the_whole_production_scope(string path)
    {
        var assessment = ChangeImpact.Select(
            Changed(Path.GetFullPath(path)),
            Graph,
            changedLinesOnly: false
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(Relations(assessment.Selection.Reasons))
            .IsEquivalentTo(["config-changed"]);
    }

    /// <summary>参照する project のソースの変更が、対象の全範囲を候補にすること</summary>
    [Test]
    public async Task A_change_in_a_referenced_project_selects_the_whole_production_scope()
    {
        var assessment = ChangeImpact.Select(
            Changed(Path.Combine(LibraryDirectory, "L.cs")),
            Graph,
            changedLinesOnly: false
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(Relations(assessment.Selection.Reasons))
            .IsEquivalentTo(["dependency-changed"]);
    }

    /// <summary>消えたファイルを、project の外や bin と obj の中であっても影響なしにしないこと</summary>
    /// <param name="path">消えたファイルの絶対 path</param>
    /// <returns>対象全体を選ぶことの検査</returns>
    [Test]
    [Arguments("/repo/src/Target/Gone.cs")]
    [Arguments("/repo/src/Shared/Linked.cs")]
    [Arguments("/repo/docs/old.md")]
    [Arguments("/repo/src/Target/bin/runtime.json")]
    [Arguments("/repo/tests/Target.Tests/obj/runtime.json")]
    public async Task A_removed_file_selects_the_whole_production_scope(string path)
    {
        var assessment = ChangeImpact.Select(
            ChangedWithDeleted([], Path.GetFullPath(path)),
            Graph,
            changedLinesOnly: false
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert.That(Relations(assessment.Selection.Reasons)).IsEquivalentTo(["file-removed"]);
    }

    /// <summary>compiler 入力との関係が不明な変更を、project の内外や拡張子だけで影響なしにしないこと</summary>
    /// <param name="path">関係を判定できない変更ファイル</param>
    /// <returns>対象全体を選ぶことの検査</returns>
    [Test]
    [Arguments("/repo/tests/Target.Tests/data/sample.json")]
    [Arguments("/repo/build/shared.props")]
    [Arguments("/repo/docs/guide.md")]
    [Arguments("/repo/src/Other/Unrelated.cs")]
    [Arguments("/repo/src/Other/Other.csproj")]
    [Arguments("/repo/src/Target/Excluded.cs")]
    [Arguments("/repo/src/Target/obj/Debug/Target.AssemblyInfo.cs")]
    [Arguments("/repo/src/Target/bin/Debug/Target.dll")]
    [Arguments("/repo/tests/Target.Tests/bin/runtime.json")]
    [Arguments("/repo/tests/Target.Tests/obj/runtime.json")]
    public async Task A_change_outside_the_known_compiler_inputs_selects_the_whole_production_scope(
        string path
    )
    {
        var assessment = ChangeImpact.Select(
            Changed(Path.GetFullPath(path)),
            Graph,
            changedLinesOnly: false
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.FullProduction).IsTrue();
        await Assert
            .That(Relations(assessment.Selection.Reasons))
            .IsEquivalentTo(["unknown-input"]);
    }

    /// <summary>候補の範囲を見分ける鍵が、範囲と変異させるファイルで変わること</summary>
    [Test]
    public async Task The_selection_key_tells_the_scope_and_the_files_apart()
    {
        var full = ChangeImpact.Select(
            Changed(Path.Combine(TargetDirectory, "A.cs")),
            Graph,
            changedLinesOnly: false
        );
        var subsetA = ChangeImpact.Select(
            Changed(Path.Combine(TargetDirectory, "A.cs")),
            Graph,
            changedLinesOnly: true
        );
        var subsetB = ChangeImpact.Select(
            Changed(Path.Combine(TargetDirectory, "B.cs")),
            Graph,
            changedLinesOnly: true
        );
        var none = ChangeImpact.Select(Changed(), Graph, changedLinesOnly: false);

        await Assert
            .That(new[] { full.Key, subsetA.Key, subsetB.Key, none.Key }.Distinct().Count())
            .IsEqualTo(4);
    }
}
