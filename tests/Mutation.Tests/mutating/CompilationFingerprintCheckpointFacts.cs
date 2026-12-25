using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class CompilationFingerprintFacts
{
    /// <summary>再開の照合では、対象とテストと上流の project の、project file、ソース、ソース以外の入力のどれが変わっても閉包の同一性が変わること</summary>
    /// <param name="input">変える入力の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("project")]
    [Arguments("reference")]
    [Arguments("test-source")]
    [Arguments("upstream-project")]
    [Arguments("upstream-source")]
    [Arguments("upstream-config")]
    public async Task A_change_anywhere_in_the_checkpoint_graph_changes_the_closure_identity(string input)
    {
        using var project = new ClosureProject();
        var graph = project.Graph();
        var before = project.Compute(checkpointGraph: graph)!;

        project.Change(input);
        var after = project.Compute(checkpointGraph: graph)!;

        await Assert.That(after.Closure).IsNotEqualTo(before.Closure);
    }

    /// <summary>compile の記録の無い参照先を持つ graph では、入力を全て確かめられないので同一性を返さないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_checkpoint_graph_with_an_unbuilt_project_gives_no_identity()
    {
        using var project = new ClosureProject();

        await Assert.That(project.Compute(checkpointGraph: project.Graph(unbuilt: true))).IsNull();
    }
}
