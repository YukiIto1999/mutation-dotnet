using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>判定の確定ごとの追記と止まった走行からの復元の検査</summary>
public sealed class SnapshotJournalFacts
{
    /// <summary>追記した判定が保存の前に process が殺されても次の継承で使えること</summary>
    /// <remarks>
    /// 連番 0 は走行の前から検出
    /// 連番 1 は追記で生存
    /// 連番 2 は追記のない未判定
    /// </remarks>
    [Test]
    public async Task Verdicts_appended_before_the_run_died_are_inherited_by_the_next_run()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        var journal = snapshots.Begin(
            fixture.Request(
                (0, new MutantVerdict.Killed(SnapshotFixture.TestName)),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );

        journal.Append(new MutantId(1), new MutantVerdict.Survived());
        journal.Dispose();

        var inherited = fixture.Inherit(snapshots);
        await Assert
            .That(inherited.Keys.Select(id => id.Value).Order().ToArray())
            .IsEquivalentTo([0, 1]);
        await Assert
            .That(inherited[new MutantId(0)])
            .IsEqualTo(new MutantVerdict.Killed(SnapshotFixture.TestName));
        await Assert.That(inherited[new MutantId(1)]).IsEqualTo(new MutantVerdict.Survived());
    }

    /// <summary>保存対象にない連番の追記を捨てて前後の判定は元の変異に帰属させて復元すること</summary>
    [Test]
    public async Task A_verdict_outside_the_snapshot_does_not_corrupt_the_journal()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        using (
            var journal = snapshots.Begin(
                fixture.Request(
                    (0, SnapshotFixture.Pending),
                    (1, SnapshotFixture.Pending),
                    (2, SnapshotFixture.Pending)
                )
            )
        )
        {
            journal.Append(new MutantId(0), new MutantVerdict.Survived());
            journal.Append(new MutantId(3), new MutantVerdict.Killed("outside"));
            journal.Append(new MutantId(1), new MutantVerdict.TimedOut());
        }

        var inherited = fixture.Inherit(snapshots);
        await Assert.That(inherited[new MutantId(0)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(inherited[new MutantId(1)]).IsEqualTo(new MutantVerdict.TimedOut());
        await Assert
            .That(await File.ReadAllTextAsync(fixture.JournalPath))
            .DoesNotContain("outside");
    }

    /// <summary>変異で増えたテストによる検出が追記からも保存からもそのテストの表示名を保って戻ること</summary>
    /// <param name="committed">走行が保存に畳み終えたか(偽なら追記の途中で停止)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_detection_by_an_added_test_keeps_its_name_across_runs(bool committed)
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        var added = new MutantVerdict.Killed("added-id") { KillerName = "Calc.Add(row: 3)" };
        using (
            var journal = snapshots.Begin(
                fixture.Request(
                    (0, SnapshotFixture.Pending),
                    (1, SnapshotFixture.Pending),
                    (2, SnapshotFixture.Pending)
                )
            )
        )
        {
            journal.Append(new MutantId(1), added);
            if (committed)
            {
                journal.Commit(
                    fixture.Request(
                        (0, SnapshotFixture.Pending),
                        (1, added),
                        (2, SnapshotFixture.Pending)
                    )
                );
            }
        }

        await Assert.That(fixture.Inherit(snapshots)[new MutantId(1)]).IsEqualTo(added);
    }

    /// <summary>単体の source で compile できなかった変異と常駐メモリの上限を超えた変異の判定が追記からも保存からもその診断と上限を保って戻ること</summary>
    /// <param name="committed">走行が保存に畳み終えたか(偽なら追記の途中で停止)</param>
    /// <param name="bloated">常駐メモリの上限を超えた変異か(偽なら compile できなかった変異)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task A_verdict_keeps_its_explanation_across_runs(bool committed, bool bloated)
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        MutantVerdict rejected = bloated
            ? new MutantVerdict.TimedOut("used more than 2048 MiB")
            : new MutantVerdict.CompileError("CS0019");
        var replayed = new HashSet<MutantId> { new(1) };
        using (
            var journal = snapshots.Begin(
                fixture.Request(
                    (0, SnapshotFixture.Pending),
                    (1, SnapshotFixture.Pending),
                    (2, SnapshotFixture.Pending)
                ) with
                {
                    SourceReplayed = replayed,
                }
            )
        )
        {
            journal.Append(new MutantId(1), rejected);
            if (committed)
            {
                journal.Commit(
                    fixture.Request(
                        (0, SnapshotFixture.Pending),
                        (1, rejected),
                        (2, SnapshotFixture.Pending)
                    ) with
                    {
                        SourceReplayed = replayed,
                    }
                );
            }
        }

        var inherited = snapshots
            .Inherit(fixture.Query(SnapshotFixture.Identity) with { SourceReplayed = replayed })
            .Verdicts;

        await Assert
            .That(inherited)
            .IsEquivalentTo(
                new Dictionary<MutantId, MutantVerdict> { [new MutantId(1)] = rejected }
            );
    }

    /// <summary>最後の行を書き終える前に殺された場合はその行を捨てて残りを使うこと</summary>
    [Test]
    public async Task A_torn_last_line_is_ignored_and_the_complete_lines_are_kept()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        var journal = snapshots.Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );
        journal.Append(new MutantId(0), new MutantVerdict.Survived());
        journal.Dispose();
        await File.AppendAllTextAsync(
            fixture.JournalPath,
            "{\"file\":\"" + fixture.SourcePath + "\",\"index\":1,\"sta"
        );

        var inherited = fixture.Inherit(snapshots);

        await Assert.That(inherited.Keys.Select(id => id.Value).ToArray()).IsEquivalentTo([0]);
    }

    /// <summary>ファイル内の変異の数を超える順番を指す行を読めない行と同じく捨てること</summary>
    [Test]
    public async Task An_entry_pointing_past_the_last_mutant_of_its_file_is_ignored()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        var journal = snapshots.Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );
        journal.Append(new MutantId(0), new MutantVerdict.Survived());
        journal.Dispose();
        await File.AppendAllTextAsync(
            fixture.JournalPath,
            "{\"file\":\""
                + fixture.SourcePath
                + "\",\"index\":"
                + fixture.Mutants.Count
                + ",\"status\":\"Killed\",\"killedBy\":\"x\"}\n"
        );

        var inherited = fixture.Inherit(snapshots);

        await Assert.That(inherited.Keys.Select(id => id.Value).ToArray()).IsEquivalentTo([0]);
    }
}
