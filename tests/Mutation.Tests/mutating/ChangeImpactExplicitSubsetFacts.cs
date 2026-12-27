using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.ChangeImpactFixture;

namespace Mutation.Tests;

/// <summary>明示した変更行の部分集合で選ぶ候補と、未分析として残す関係の検査</summary>
public sealed class ChangeImpactExplicitSubsetFacts
{
    /// <summary>明示した変更行の部分集合が、変えたソースだけを候補にし、広げずに、テストなどの届く関係を未分析として残すこと</summary>
    [Test]
    public async Task The_explicit_changed_line_subset_stays_narrow_and_records_what_it_leaves_unanalysed()
    {
        var changes = Changed(
            Path.Combine(TargetDirectory, "A.cs"),
            Path.Combine(TestDirectory, "ATests.cs"),
            Path.GetFullPath("/repo/Directory.Build.props")
        );

        var assessment = ChangeImpact.Select(changes, Graph, changedLinesOnly: true);

        await Assert.That(assessment.Selection.Scope is SelectionScope.ExplicitSubset).IsTrue();
        await Assert
            .That(assessment.Files!.ToArray())
            .IsEquivalentTo([Path.Combine(TargetDirectory, "A.cs")]);
        await Assert
            .That(Relations(assessment.Selection.Reasons))
            .IsEquivalentTo(["production-changed"]);
        await Assert
            .That(Relations(assessment.Selection.Unanalysed))
            .IsEquivalentTo(["callers-of-changed-production", "config-changed", "test-changed"]);
    }

    /// <summary>テストだけの変更に明示した変更行の部分集合を求めても、候補は空でも影響なしとは記録せず、テストの変更を未分析として残すこと</summary>
    [Test]
    public async Task A_test_only_change_under_the_explicit_subset_is_not_recorded_as_no_impact()
    {
        var assessment = ChangeImpact.Select(
            Changed(Path.Combine(TestDirectory, "ATests.cs")),
            Graph,
            changedLinesOnly: true
        );

        await Assert.That(assessment.Selection.Scope is SelectionScope.ExplicitSubset).IsTrue();
        await Assert.That(assessment.Files).IsEmpty();
        await Assert.That(assessment.Selection.Reasons).IsEmpty();
        await Assert
            .That(Relations(assessment.Selection.Unanalysed))
            .IsEquivalentTo(["test-changed"]);
    }

    /// <summary>対象の入力に届く変更がなければ、明示した変更行の部分集合も影響なしになること</summary>
    [Test]
    public async Task Nothing_reaching_the_target_is_no_impact_under_the_explicit_subset_too()
    {
        var assessment = ChangeImpact.Select(Changed(), Graph, changedLinesOnly: true);

        await Assert.That(assessment.Selection.Scope is SelectionScope.NoImpact).IsTrue();
        await Assert.That(assessment.Selection.Unanalysed).IsEmpty();
    }
}
