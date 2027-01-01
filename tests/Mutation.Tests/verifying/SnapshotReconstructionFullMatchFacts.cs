using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;
using static Mutation.Tests.SnapshotDocuments;

namespace Mutation.Tests;

/// <summary>保存を全体として再構築してよいかを決める完全一致の判定の検査</summary>
public sealed class SnapshotReconstructionFullMatchFacts
{
    /// <summary>保存と今回の全体の指紋が共に有り一致したときだけ完全一致になること</summary>
    [Test]
    public async Task Full_match_requires_the_same_known_fingerprint()
    {
        var document = Document() with { CompilationFingerprint = SnapshotFixture.Fingerprint };

        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(
                    document,
                    Result.Succeeded(SnapshotFixture.Identity)
                )
            )
            .IsTrue();
        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(
                    document,
                    Result.Succeeded(SnapshotFixture.Identity with { Fingerprint = "other" })
                )
            )
            .IsFalse();
        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(
                    document with
                    {
                        CompilationFingerprint = null,
                    },
                    UnverifiedInputs.Identity
                )
            )
            .IsFalse();
        await Assert
            .That(SnapshotReconstruction.IsFullMatch(document, UnverifiedInputs.Identity))
            .IsFalse();
        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(null, Result.Succeeded(SnapshotFixture.Identity))
            )
            .IsFalse();
    }

    /// <summary>単体の source で判定した変異を持つ保存は build し直す全 project の入力も一致すると示せるときだけ完全一致になり持たない保存はそれによらないこと</summary>
    /// <param name="replayed">保存に単体の source で判定した変異があるか</param>
    /// <param name="saved">保存が持つ同一性(確かめられなかった保存は不在)</param>
    /// <param name="current">今回の同一性(確かめられなければ不在)</param>
    /// <param name="matches">完全一致か</param>
    [Test]
    [Arguments(true, "replay", "replay", true)]
    [Arguments(true, "replay", "another-replay", false)]
    [Arguments(true, null, null, false)]
    [Arguments(false, "replay", "another-replay", true)]
    [Arguments(false, null, null, true)]
    public async Task A_replayed_verdict_needs_the_inputs_of_every_rebuilt_project(
        bool replayed,
        string? saved,
        string? current,
        bool matches
    )
    {
        var mutants = Document().Files["a.cs"];
        var document = Document() with
        {
            CompilationFingerprint = SnapshotFixture.Fingerprint,
            ReplayIdentity = saved,
            Files = Saved(
                ("a.cs", [mutants[0], mutants[1] with { SourceReplayed = replayed }]),
                ("b.cs", [mutants[0]])
            ),
        };

        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(
                    document,
                    Result.Succeeded(
                        SnapshotFixture.Identity with
                        {
                            Replay = UnverifiedInputs.Digest(current),
                        }
                    )
                )
            )
            .IsEqualTo(matches);
    }

    /// <summary>閉包の同一性が同じで全体の指紋だけが違う走行が判定を継承しても全体を再構築しないこと</summary>
    /// <remarks>
    /// 閉包の同一性が同じで全体の指紋だけが違う走行の例は差分運用の範囲だけが違う走行
    /// 対のうち変異ごとの継承を決めるのは閉包の同一性
    /// 対のうち全体の再構築を決めるのは全体の指紋
    /// </remarks>
    [Test]
    public async Task An_identity_with_the_same_closure_and_another_fingerprint_inherits_but_never_rebuilds_in_full()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        using var journal = snapshots.Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );
        journal.Commit(
            fixture.Request(
                (0, new MutantVerdict.Killed("a")),
                (1, new MutantVerdict.Survived()),
                (2, new MutantVerdict.TimedOut())
            )
        );
        Result<ReuseIdentity, UnverifiedInput> narrowed = Result.Succeeded(
            SnapshotFixture.Identity with
            {
                Fingerprint = "narrower-scope",
            }
        );

        var rebuilt = fixture.Rebuild(snapshots, narrowed);
        var inherited = snapshots.Inherit(fixture.Query(narrowed)).Verdicts;

        await Assert.That(rebuilt).IsNull();
        await Assert
            .That(inherited.Keys.Select(id => id.Value).Order().ToArray())
            .IsEquivalentTo([0, 1, 2]);
    }

    /// <summary>再利用の同一性を示せない走行が全件を確定した保存からも何も再構築も継承もしないこと</summary>
    [Test]
    public async Task Without_an_identity_a_complete_snapshot_is_neither_rebuilt_nor_inherited()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        using var journal = snapshots.Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );
        journal.Commit(
            fixture.Request(
                (0, new MutantVerdict.Killed("a")),
                (1, new MutantVerdict.Survived()),
                (2, new MutantVerdict.TimedOut())
            )
        );

        var rebuilt = fixture.Rebuild(snapshots, UnverifiedInputs.Identity);
        var inherited = snapshots.Inherit(fixture.Query(UnverifiedInputs.Identity)).Verdicts;

        await Assert.That(rebuilt).IsNull();
        await Assert.That(inherited).IsEmpty();
    }
}
