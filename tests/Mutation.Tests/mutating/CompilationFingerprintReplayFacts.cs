using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class CompilationFingerprintFacts
{
    /// <summary>対象とテストと上流の project の、project file、ソース、ソース以外の入力のどれが変わっても、単体の source での検査の同一性が変わること</summary>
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
        var before = project.Compute()!;

        project.Change(input);
        var after = project.Compute()!;

        await Assert.That(after.Replay).IsNotEqualTo(before.Replay);
        await Assert.That(after.Closure != before.Closure).IsEqualTo(closureChanges);
    }

    /// <summary>テストか上流の project の compile の引数が変わると、file が同じでも、単体の source での検査の同一性だけが変わること</summary>
    /// <param name="upstream">上流の project の引数を変えるか。偽ならテストの project</param>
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

        var before = project.Compute(graph: graph)!;
        var after = project.Compute(graph: changed)!;

        await Assert.That(after.Replay).IsNotEqualTo(before.Replay);
        await Assert.That(after with { Replay = before.Replay }).IsEqualTo(before);
    }

    /// <summary>参照先の記録の順だけが違う build が、同じ同一性を持つこと</summary>
    [Test]
    public async Task The_order_of_the_referenced_projects_does_not_matter()
    {
        using var project = new ClosureProject();
        var graph = project.Graph();
        var second = new ProjectInputs(project.PathOf("test-support-file"), [], [])
        {
            Arguments = ["/define:SECOND"],
        };

        var recorded = project.Compute(
            graph: graph with
            {
                Upstream = [graph.Upstream[0], second],
            }
        );
        var reversed = project.Compute(
            graph: graph with
            {
                Upstream = [second, graph.Upstream[0]],
            }
        );

        await Assert.That(reversed).IsEqualTo(recorded);
    }

    /// <summary>compile の記録の無い参照先を持つか、読めない入力を持つ project があれば、単体の source での検査の同一性だけを不在にすること</summary>
    /// <param name="unbuilt">compile の記録の無い参照先を持たせるか。偽なら上流のソースを消す</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_rebuilt_project_that_cannot_be_checked_leaves_only_the_replay_identity_absent(
        bool unbuilt
    )
    {
        using var project = new ClosureProject();
        var before = project.Compute()!;
        if (!unbuilt)
        {
            project.Remove("upstream-source");
        }

        var after = project.Compute(graph: project.Graph(unbuilt))!;

        await Assert.That(after).IsEqualTo(before with { Replay = null });
    }
}
