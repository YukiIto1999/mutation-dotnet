using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class CompilationFingerprintFacts
{
    /// <summary>対象とテストと上流の project の project file・ソース・ソース以外の入力のどれが変わっても単体の source での検査の同一性が変わること</summary>
    /// <param name="input">変える入力の名前</param>
    /// <param name="closureChanges">対象の compile とテストの実行の閉包にも入る入力か</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("project", false)]
    [Arguments("reference", true)]
    [Arguments("test-source", false)]
    [Arguments("test-assembly", true)]
    [Arguments("upstream-project", false)]
    [Arguments("upstream-source", false)]
    [Arguments("upstream-config", false)]
    public async Task A_change_to_any_rebuilt_project_changes_the_replay_identity(
        string input,
        bool closureChanges
    )
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();

        project.Change(input);
        var after = project.Compute().Verified();

        await Assert.That(after.Replay.Verified()).IsNotEqualTo(before.Replay.Verified());
        await Assert.That(after.Closure != before.Closure).IsEqualTo(closureChanges);
    }

    /// <summary>テストか上流の project の compile の引数が変わると file が同じでも単体の source での検査の同一性だけが変わること</summary>
    /// <param name="upstream">上流の project の引数を変えるか(偽ならテストの project)</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Another_compiler_argument_of_a_rebuilt_project_changes_only_the_replay_identity(
        bool upstream
    )
    {
        using var project = new ClosureProject();
        var graph = project.Graph();
        string[] defined = ["/define:OTHER"];
        var changed = upstream
            ? graph with
            {
                Upstream = [graph.Upstream[0] with { Arguments = defined }],
            }
            : graph with
            {
                Test = graph.Test with { Arguments = defined },
            };

        var before = project.Compute(graph: graph).Verified();
        var after = project.Compute(graph: changed).Verified();

        await Assert.That(after.Replay.Verified()).IsNotEqualTo(before.Replay.Verified());
        await Assert.That(after with { Replay = before.Replay }).IsEqualTo(before);
    }

    /// <summary>参照先の記録の順だけが違う build が同じ同一性を持つこと</summary>
    [Test]
    public async Task The_order_of_the_referenced_projects_does_not_matter()
    {
        using var project = new ClosureProject();
        var graph = project.Graph();
        var second = new ProjectInputs(project.PathOf("test-support-file"), [], [])
        {
            Arguments = ["/define:SECOND"],
        };

        var recorded = project
            .Compute(graph: graph with { Upstream = [graph.Upstream[0], second] })
            .Verified();
        var reversed = project
            .Compute(graph: graph with { Upstream = [second, graph.Upstream[0]] })
            .Verified();

        await Assert.That(reversed).IsEqualTo(recorded);
    }

    /// <summary>compile の記録の無い参照先を持つか読めない入力を持つ project があれば単体の source での検査の同一性だけを示せずそれを返すこと</summary>
    /// <param name="unbuilt">compile の記録の無い参照先を持たせるかどうかを示す値(偽なら上流のソースを削除)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_rebuilt_project_that_cannot_be_checked_leaves_only_the_replay_identity_unverified(
        bool unbuilt
    )
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();
        if (!unbuilt)
        {
            project.Remove("upstream-source");
        }

        var after = project.Compute(graph: project.Graph(unbuilt)).Verified();

        await Assert.That(after with { Replay = before.Replay }).IsEqualTo(before);
        await Assert
            .That(after.Replay.UnverifiedPath())
            .IsEqualTo(
                unbuilt
                    ? project.Graph(unbuilt).UnbuiltProjects.Single()
                    : project.PathOf("upstream-source")
            );
    }
}
