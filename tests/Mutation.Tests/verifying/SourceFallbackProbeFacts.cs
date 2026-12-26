using Mutation.Domain;
using TUnit.Assertions.Enums;
using static Mutation.Tests.SourceFallbackHarness;

namespace Mutation.Tests;

/// <summary>単体ソース候補を compiler の検査器にかけ、拒否を build なしで確定し、残りを増分 build に回すことの検査</summary>
public sealed class SourceFallbackProbeFacts
{
    /// <summary>検査器が拒否した変異は build せずに compile error とし、検査器を使えない変異は理由を残して増分 build で判定すること</summary>
    [Test]
    public async Task Probe_rejections_become_compile_errors_and_only_the_rest_are_rebuilt()
    {
        var scene = new ReferenceScene();
        scene.Subject = new CscInvocation(scene.Projects.ProjectPath, [], "obj/Target.dll");
        scene.Probes["k1"] = new ProbeOutcome.Rejected("Rules.cs(1,1): error CS0019");
        scene.Probes["k2"] = new ProbeOutcome.Unavailable("compiler の検査器: 応答が無い");
        scene.Candidates = [scene.Candidate("k2"), scene.Candidate("k3")];

        var result = await JudgeAll(scene, Member(1, "k1"), Member(2, "k2"), Member(3, "k3") with { SourceEdit = null });

        await Assert.That(Verdicts(result)).IsEquivalentTo(["CompileError:Rules.cs(1,1): error CS0019", "Survived", "Survived"], CollectionOrdering.Matching);
        await Assert.That(scene.Probed.Select(key => key ?? "keyless")).IsEquivalentTo(["k1", "k2"], CollectionOrdering.Matching);
        await Assert.That(scene.Builds.Select(build => build.Built)).IsEquivalentTo([ReferenceScene.Original, "k2", "k3"], CollectionOrdering.Matching);
        await Assert.That(Unavailable(result)).IsEquivalentTo(["2:compiler の検査器: 応答が無い", "3:source の編集として表せない"], CollectionOrdering.Matching);
        await Assert.That(result.ProbeMutantIds!).IsEquivalentTo([new MutantId(1)]);
        await Assert.That(result.SourceEvidence![new MutantId(1)]).EndsWith("/1/probe.json");
    }

    /// <summary>対象を compile した csc の記録が無ければ検査器にかけず、理由を残して増分 build で判定すること</summary>
    [Test]
    public async Task Without_a_compile_record_nothing_is_probed()
    {
        var scene = new ReferenceScene();
        scene.Candidates = [scene.Candidate("k1")];

        var result = await JudgeAll(scene, Member(1, "k1"));

        await Assert.That(Verdicts(result)).IsEquivalentTo(["Survived"]);
        await Assert.That(scene.Probed).IsEmpty();
        await Assert.That(Unavailable(result)).IsEquivalentTo(["1:対象を compile した csc の記録が無い"]);
    }

    /// <summary>検査器を使えなかった変異の連番と理由の、連番順の要約</summary>
    private static IEnumerable<string> Unavailable(TargetResult result) =>
        result.ProbeUnavailable!.OrderBy(pair => pair.Key.Value).Select(pair => $"{pair.Key.Value}:{pair.Value}");
}
