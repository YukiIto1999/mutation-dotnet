using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>判定の一つの段の間に入力が置き換わったときの、段の停止と、残す判定の選び方の検査</summary>
public sealed class InputGateFacts
{
    /// <summary>この検査の変異</summary>
    private static readonly MutantId Id = new(0);

    /// <summary>置き換わる前に取り下げられた判定は、置き換わった後に確定した判定も含めて残さず、置き換わりを未判定の理由にすること</summary>
    [Test]
    public async Task A_verdict_withdrawn_before_the_replacement_does_not_stand()
    {
        var inputs = new ReplaceableInputs();
        await using var gate = new InputGate(
            inputs,
            InputScope.Deployed,
            (_, _) => { },
            CancellationToken.None
        );
        gate.Record(Id, new MutantVerdict.Survived());
        gate.Record(Id, new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");

        await Assert.That(Replaced(gate)).IsEquivalentTo(["/deployed/Library.dll"]);
    }

    /// <summary>始める前に入力が置き換わっていた段は、始めから止まっていること</summary>
    [Test]
    public async Task A_stage_that_starts_after_the_replacement_is_already_stopped()
    {
        var inputs = new ReplaceableInputs();
        inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");

        await using var gate = new InputGate(
            inputs,
            InputScope.Deployed,
            (_, _) => { },
            CancellationToken.None
        );

        await Assert.That(gate.Cancellation.IsCancellationRequested).IsTrue();
    }

    /// <summary>一度見つけた置き換わりは、file が元の内容に戻っても取り消さず、その後の判定を採らないこと</summary>
    [Test]
    public async Task A_replacement_stands_after_the_file_is_put_back()
    {
        var recorded = new List<MutantVerdict>();
        var inputs = new ReplaceableInputs();
        inputs.Replace(InputScope.Deployed, "/deployed/Library.dll");
        await using var gate = new InputGate(
            inputs,
            InputScope.Deployed,
            (_, verdict) => recorded.Add(verdict),
            CancellationToken.None
        );
        inputs.PutBack();

        gate.Record(Id, new MutantVerdict.Survived());

        await Assert.That(recorded).IsEmpty();
        await Assert.That(Replaced(gate)).IsEquivalentTo(["/deployed/Library.dll"]);
    }

    /// <summary>段が変異を検出と判定して終わったときの、変異の未判定の理由になった、置き換わった file</summary>
    private static IReadOnlyList<string> Replaced(InputGate gate)
    {
        var judged = FakePipeline.RebuiltResult("Target", [FakePipeline.MutantOf(Id.Value)]);
        return (
            (UnjudgedCause.InputsChanged)
                ((MutantVerdict.Unjudged)gate.Settle(judged, [Id]).Verdicts[Id]).Cause
        ).Paths;
    }
}
