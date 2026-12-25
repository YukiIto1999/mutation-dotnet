extern alias mutationWorker;

using mutationWorker::Mutation.Protocol;
using System.Reflection;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>起動時の活性化の指示が、名指しした対象だけに効くことの検査</summary>
public sealed class InjectionContractFacts
{
    /// <summary>宛先の一致した活性化の指示だけを、活性化済みの変異として読むこと</summary>
    /// <param name="instruction">環境変数の値</param>
    /// <param name="expected">対象 Subject に活性化した変異の連番</param>
    [Test]
    [Arguments("5@Subject", 5)]
    [Arguments("5@subject", 5)]
    [Arguments("-1@Subject", -1)]
    [Arguments("5@Other", null)]
    [Arguments("5@Other@Subject", null)]
    [Arguments("coverage@Subject", null)]
    [Arguments("5", null)]
    [Arguments("", null)]
    [Arguments(null, null)]
    public async Task Only_an_activation_addressed_to_the_target_counts(string? instruction, int? expected) =>
        await Assert.That(InjectionContract.Activated(instruction, "Subject")).IsEqualTo(expected);

    /// <summary>注入した切替クラスが、自分の assembly を宛先とする指示だけに起動時から従うこと</summary>
    [Test]
    [NotInParallel]
    public async Task An_instrumented_assembly_ignores_an_instruction_for_another_assembly()
    {
        const string source = "public static class Sample { public static bool Below(int a, int b) => a < b; }";
        var addressed = Snippet.EmitWithSchemata(source).Assembly;
        var covered = Snippet.EmitWithSchemata(source).Assembly;
        var bystander = Snippet.EmitWithSchemata(source).Assembly;

        Use(addressed, InjectionContract.Activation(0, addressed.GetName().Name!));
        Use(bystander, InjectionContract.Activation(0, addressed.GetName().Name!));
        Use(covered, InjectionContract.Coverage(covered.GetName().Name!));

        await Assert.That(Switch<bool>(addressed, "TakeReached")).IsTrue();
        await Assert.That(Switch<bool>(bystander, "TakeReached")).IsFalse();
        await Assert.That(Switch<int[]>(covered, "DrainHits")).IsNotEmpty();
        await Assert.That(Switch<int[]>(bystander, "DrainHits")).IsEmpty();
    }

    /// <summary>指示を環境変数に置いた、変異を埋めた assembly の最初の使用</summary>
    private static void Use(Assembly assembly, string instruction)
    {
        var outer = Environment.GetEnvironmentVariable(InjectionContract.SwitchEnvironmentVariable);
        Environment.SetEnvironmentVariable(InjectionContract.SwitchEnvironmentVariable, instruction);
        try
        {
            assembly.GetType("Sample")!.GetMethod("Below")!.Invoke(null, [1, 2]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(InjectionContract.SwitchEnvironmentVariable, outer);
        }
    }

    /// <summary>切替クラスの観測の取り出し</summary>
    private static T Switch<T>(Assembly assembly, string method) =>
        (T)assembly.GetType("MutationInjected.MutantSwitch")!.GetMethod(method)!.Invoke(null, [])!;
}
