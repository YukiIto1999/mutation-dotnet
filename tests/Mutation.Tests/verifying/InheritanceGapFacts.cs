using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>前回の保存から判定を継承できないときに利用者へ伝える理由の検査</summary>
public sealed class InheritanceGapFacts
{
    /// <summary>保存した走行の同一性</summary>
    private static readonly ReuseIdentity Saved = SnapshotFixture.Identity with { Run = "run" };

    /// <summary>共通の入力の違いと対象の入力の違いを別の理由に分けること</summary>
    /// <param name="closure">今回の閉包の同一性</param>
    /// <param name="run">全対象に共通する部分の今回の同一性</param>
    /// <param name="expected">伝える理由の種類(継承できれば不在)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(SnapshotFixture.ClosureIdentity, "run", null)]
    [Arguments("another", "another", typeof(InheritanceGap.RunInputs))]
    [Arguments("another", "run", typeof(InheritanceGap.TargetInputs))]
    public async Task The_reason_names_which_inputs_differ(
        string closure,
        string run,
        Type? expected
    )
    {
        using var fixture = new SnapshotFixture();
        Save(fixture, Result.Succeeded(Saved));

        var inheritance = new Snapshots().Inherit(
            fixture.Query(Saved with { Closure = closure, Run = run })
        );

        await Assert.That(inheritance.Gap?.GetType()).IsEqualTo(expected);
        await Assert.That(inheritance.Verdicts.Count).IsEqualTo(expected is null ? 3 : 0);
    }

    /// <summary>確かめられない入力は保存の有無によらずその入力を理由に挙げること</summary>
    /// <remarks>保存が無いことだけを伝えると次の走行も継承できないことがもう一度走らせるまで分からない状態</remarks>
    /// <param name="saved">前回の保存があるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_unverified_input_is_the_reason_with_or_without_a_save(bool saved)
    {
        using var fixture = new SnapshotFixture();
        if (saved)
        {
            Save(fixture, Result.Succeeded(Saved));
        }

        var inheritance = new Snapshots().Inherit(fixture.Query(UnverifiedInputs.Identity));

        await Assert
            .That(inheritance.Gap)
            .IsEqualTo(new InheritanceGap.Unverifiable(UnverifiedInputs.Unreadable));
        await Assert.That(inheritance.Verdicts).IsEmpty();
    }

    /// <summary>保存が無いことと同一性を示せなかった走行の保存を別の理由に分けること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_missing_save_differs_from_a_save_without_an_identity()
    {
        using var fixture = new SnapshotFixture();

        var missing = new Snapshots().Inherit(fixture.Query(Saved));
        Save(fixture, UnverifiedInputs.Identity);
        var unverified = new Snapshots().Inherit(fixture.Query(Saved));

        await Assert.That(missing.Gap).IsEqualTo(new InheritanceGap.NoSave());
        await Assert.That(unverified.Gap).IsEqualTo(new InheritanceGap.SaveUnverified());
    }

    /// <summary>単体の source で判定した変異だけの対象では build し直す project の入力の違いを理由に挙げるが継承できる変異があれば挙げないこと</summary>
    /// <param name="saved">build し直す全 project の入力について保存が持つ同一性(確かめられなかった保存は不在)</param>
    /// <param name="current">今回の同一性(確かめられなければ不在)</param>
    /// <param name="replayed">判定を単体の source で求める変異の件数</param>
    /// <param name="expected">伝える理由の種類(理由が無ければ不在)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("replay", "another", 3, typeof(InheritanceGap.TargetInputs))]
    [Arguments(null, "replay", 3, typeof(InheritanceGap.SaveUnverified))]
    [Arguments("replay", null, 3, typeof(InheritanceGap.Unverifiable))]
    [Arguments("replay", "another", 2, null)]
    public async Task The_inputs_of_the_rebuilt_projects_are_the_reason_when_nothing_else_is_inherited(
        string? saved,
        string? current,
        int replayed,
        Type? expected
    )
    {
        using var fixture = new SnapshotFixture();
        var ids = fixture.Mutants.Take(replayed).Select(mutant => mutant.Id).ToHashSet();
        Save(
            fixture,
            Result.Succeeded(Saved with { Replay = UnverifiedInputs.Digest(saved) }),
            ids
        );

        var inheritance = new Snapshots().Inherit(
            fixture.Query(Saved with { Replay = UnverifiedInputs.Digest(current) }) with
            {
                SourceReplayed = ids,
            }
        );

        await Assert.That(inheritance.Gap?.GetType()).IsEqualTo(expected);
        await Assert.That(inheritance.Verdicts.Count).IsEqualTo(3 - replayed);
    }

    /// <summary>全ての変異を検出した走行の保存</summary>
    /// <param name="fixture">保存先と変異</param>
    /// <param name="identity">保存する同一性</param>
    /// <param name="replayed">単体の source で判定した変異(不在なら該当する変異なし)</param>
    private static void Save(
        SnapshotFixture fixture,
        Result<ReuseIdentity, UnverifiedInput> identity,
        HashSet<MutantId>? replayed = null
    )
    {
        var killed = new MutantVerdict.Killed("t");
        SnapshotStore.Write(
            SnapshotStore.Describe(
                fixture.Request((0, killed), (1, killed), (2, killed)) with
                {
                    Identity = identity,
                    SourceReplayed = replayed ?? [],
                }
            ),
            fixture.SnapshotPath
        );
    }
}
