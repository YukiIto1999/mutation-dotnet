using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>前回の保存から判定を継承できないときに、利用者へ伝える理由の検査</summary>
public sealed class InheritanceGapFacts
{
    /// <summary>保存した走行の同一性</summary>
    private static readonly ReuseIdentity Saved = SnapshotFixture.Identity with { Run = "run" };

    /// <summary>共通の入力の違い、対象の入力の違い、同一性の不在を、別の理由に分けること</summary>
    /// <param name="closure">今回の閉包の同一性。入力を読めなかった走行は不在</param>
    /// <param name="run">今回の、全対象で共通の部分の同一性</param>
    /// <param name="expected">伝える理由。継承できれば不在</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(SnapshotFixture.ClosureIdentity, "run", null)]
    [Arguments("another", "another", InheritanceGap.RunInputs)]
    [Arguments("another", "run", InheritanceGap.TargetInputs)]
    [Arguments(null, "run", InheritanceGap.Unverifiable)]
    public async Task The_reason_names_which_inputs_differ(
        string? closure,
        string run,
        InheritanceGap? expected
    )
    {
        using var fixture = new SnapshotFixture();
        Save(fixture, Saved);
        var current = closure is null ? null : Saved with { Closure = closure, Run = run };

        var inheritance = new Snapshots().Inherit(fixture.Query(current));

        await Assert.That(inheritance.Gap).IsEqualTo(expected);
        await Assert.That(inheritance.Verdicts.Count).IsEqualTo(expected is null ? 3 : 0);
    }

    /// <summary>保存が無いことと、同一性を示せなかった走行の保存を、別の理由に分けること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_missing_save_differs_from_a_save_without_an_identity()
    {
        using var fixture = new SnapshotFixture();

        var missing = new Snapshots().Inherit(fixture.Query(Saved));
        Save(fixture, null);
        var unverifiable = new Snapshots().Inherit(fixture.Query(Saved));

        await Assert.That(missing.Gap).IsEqualTo(InheritanceGap.NoSave);
        await Assert.That(unverifiable.Gap).IsEqualTo(InheritanceGap.Unverifiable);
    }

    /// <summary>全ての変異を検出した走行の保存</summary>
    /// <param name="fixture">保存先と変異</param>
    /// <param name="identity">保存する同一性</param>
    private static void Save(SnapshotFixture fixture, ReuseIdentity? identity)
    {
        var killed = new MutantVerdict.Killed("t");
        SnapshotStore.Write(
            SnapshotStore.Describe(
                fixture.Request((0, killed), (1, killed), (2, killed)) with
                {
                    Identity = identity,
                }
            ),
            fixture.SnapshotPath
        );
    }
}
