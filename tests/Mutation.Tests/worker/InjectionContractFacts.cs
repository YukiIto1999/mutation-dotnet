extern alias mutationWorker;
using System.Reflection;

using mutationWorker::Mutation.Protocol;
using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>起動時の指示が、名指しした変異 assembly だけに効くことの検査</summary>
public sealed class InjectionContractFacts
{
    /// <summary>注入先の、変異を一つ持つソース</summary>
    private const string Source =
        "public static class Sample { public static bool Below(int a, int b) => a < b; }";

    /// <summary>活性化の指示だけを、活性化した変異として読むこと</summary>
    /// <param name="instruction">起動時の指示</param>
    /// <param name="expected">活性化した変異の連番</param>
    [Test]
    [Arguments("5", 5)]
    [Arguments("-1", -1)]
    [Arguments(InjectionContract.CoverageInstruction, null)]
    [Arguments(InjectionContract.NoInstruction, null)]
    [Arguments(null, null)]
    public async Task Only_an_activation_names_a_mutant(string? instruction, int? expected) =>
        await Assert.That(InjectionContract.Activated(instruction)).IsEqualTo(expected);

    /// <summary>注入した切替クラスが、自分を宛先とする指示だけに起動時から従うこと</summary>
    [Test]
    [NotInParallel]
    public async Task An_instrumented_assembly_ignores_an_instruction_for_another_assembly()
    {
        var (activated, unactivated) = Pair(InjectionContract.Activation(0));
        var (covered, uncovered) = Pair(InjectionContract.CoverageInstruction);

        await Assert.That(StartupSwitch.Ask<bool>(activated, "TakeReached")).IsTrue();
        await Assert.That(StartupSwitch.Ask<bool>(unactivated, "TakeReached")).IsFalse();
        await Assert.That(StartupSwitch.Ask<int[]>(covered, "DrainHits")).IsNotEmpty();
        await Assert.That(StartupSwitch.Ask<int[]>(uncovered, "DrainHits")).IsEmpty();
    }

    /// <summary>worker が、渡されたはずの指示に従っていない切替クラスを受け入れないこと</summary>
    [Test]
    [NotInParallel]
    public async Task A_worker_refuses_a_switch_that_did_not_follow_its_instruction()
    {
        var instruction = InjectionContract.Activation(0);
        var (followed, ignored) = Pair(instruction);

        await Assert.That(() => SwitchAccessor.Bind(followed, instruction)).ThrowsNothing();
        await Assert
            .That(() => SwitchAccessor.Bind(ignored, instruction))
            .Throws<InvalidOperationException>();
        await Assert
            .That(() => SwitchAccessor.Bind(followed, InjectionContract.NoInstruction))
            .Throws<InvalidOperationException>();
    }

    /// <summary>同じソースを埋めた二つの assembly を、片方だけを宛先とする指示の下で使った結果</summary>
    /// <param name="instruction">起動時の指示</param>
    /// <returns>宛先の assembly と、宛先でない assembly</returns>
    private static (Assembly Addressed, Assembly Bystander) Pair(string instruction)
    {
        var addressed = Snippet.EmitWithSchemata(Source).Assembly;
        var bystander = Snippet.EmitWithSchemata(Source).Assembly;
        // Snippet は、その都度変わる assembly の名前をそのまま宛先にする
        StartupSwitch.Under(
            addressed.GetName().Name!,
            instruction,
            () =>
            {
                foreach (var assembly in new[] { addressed, bystander })
                {
                    assembly.GetType("Sample")!.GetMethod("Below")!.Invoke(null, [1, 2]);
                }
            }
        );
        return (addressed, bystander);
    }
}
