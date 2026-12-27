using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>追記の記録を始め、始め直し、保存に畳み、閉じるまでの検査</summary>
public sealed class SnapshotJournalLifetimeFacts
{
    /// <summary>判定を確定するたびに記録が一行ずつ増え、実行の途中でも読めること</summary>
    [Test]
    public async Task The_journal_gains_one_line_per_verdict_while_the_run_is_still_going()
    {
        using var fixture = new SnapshotFixture();
        using var journal = new Snapshots().Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );

        var lines = new List<int> { LineCount(fixture) };
        journal.Append(new MutantId(2), new MutantVerdict.Killed(SnapshotFixture.TestName));
        lines.Add(LineCount(fixture));
        journal.Append(new MutantId(0), new MutantVerdict.TimedOut());
        lines.Add(LineCount(fixture));

        await Assert.That(lines.ToArray()).IsEquivalentTo([1, 2, 3]);
    }

    /// <summary>全件の判定を確定して保存に畳むと、記録を取り除き、全体の再構築に一致する保存を残すこと</summary>
    [Test]
    public async Task Commit_of_settled_verdicts_removes_the_journal_and_matches_in_full()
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

        await Assert.That(File.Exists(fixture.JournalPath)).IsFalse();
        var rebuilt = fixture.Rebuild(snapshots);
        await Assert.That(rebuilt).IsNotNull();
        await Assert
            .That(rebuilt!.Verdicts[new MutantId(2)])
            .IsEqualTo(new MutantVerdict.TimedOut());
    }

    /// <summary>未判定が残る保存が、全体の再構築に一致せず、確定した判定だけを継承に残すこと</summary>
    [Test]
    public async Task Commit_with_an_unjudged_mutant_never_matches_in_full_and_keeps_the_settled_verdicts()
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
                (2, SnapshotFixture.Pending)
            )
        );

        await Assert.That(File.Exists(fixture.JournalPath)).IsFalse();
        var rebuilt = fixture.Rebuild(snapshots);
        await Assert.That(rebuilt).IsNull();
        await Assert
            .That(fixture.Inherit(snapshots).Keys.Select(id => id.Value).Order().ToArray())
            .IsEquivalentTo([0, 1]);
    }

    /// <summary>前の走行が残した記録を、新しい走行の開始が置き換えること</summary>
    [Test]
    public async Task Begin_replaces_a_journal_left_by_an_earlier_run()
    {
        using var fixture = new SnapshotFixture();
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.JournalPath)!);
        await File.WriteAllTextAsync(fixture.JournalPath, "stale\nlines\n");

        using var journal = new Snapshots().Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );

        var lines = await File.ReadAllLinesAsync(fixture.JournalPath);
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(lines[0]).StartsWith("{\"begin\":");
    }

    /// <summary>記録を置き換えても、前の記録を開いていた読み手には前の記録がそのまま読めること</summary>
    [Test]
    public async Task Begin_leaves_a_reader_of_the_earlier_journal_with_the_whole_earlier_content()
    {
        using var fixture = new SnapshotFixture();
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.JournalPath)!);
        const string earlier = "stale\nlines\n";
        await File.WriteAllTextAsync(fixture.JournalPath, earlier);
        using var reader = new FileStream(
            fixture.JournalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );

        using var journal = new Snapshots().Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );

        using var text = new StreamReader(reader);
        await Assert.That(await text.ReadToEndAsync()).IsEqualTo(earlier);
    }

    /// <summary>記録を閉じると、記録の file を他が排他で開けるようになること</summary>
    [Test]
    public async Task Disposing_the_journal_releases_its_file()
    {
        using var fixture = new SnapshotFixture();
        var journal = new Snapshots().Begin(
            fixture.Request(
                (0, SnapshotFixture.Pending),
                (1, SnapshotFixture.Pending),
                (2, SnapshotFixture.Pending)
            )
        );
        var openableWhileLive = CanOpenExclusively(fixture.JournalPath);

        journal.Dispose();

        await Assert.That(openableWhileLive).IsFalse();
        await Assert.That(CanOpenExclusively(fixture.JournalPath)).IsTrue();
    }

    /// <summary>記録を始め直すと、始め直す前の記録の file を他が排他で開けるようになること</summary>
    [Test]
    public async Task Restarting_the_journal_releases_the_file_it_replaces()
    {
        using var fixture = new SnapshotFixture();
        var begun = fixture.Request([
            .. fixture.Mutants.Select(mutant => (mutant.Id.Value, SnapshotFixture.Pending)),
        ]);
        using var journal = new Snapshots().Begin(begun);
        var replaced = fixture.JournalPath + ".replaced";
        File.Move(fixture.JournalPath, replaced);
        var openableBefore = CanOpenExclusively(replaced);

        journal.Restart(begun);

        await Assert.That(openableBefore).IsFalse();
        await Assert.That(CanOpenExclusively(replaced)).IsTrue();
    }

    /// <summary>始め直した記録が、前に追記した判定を捨て、始め直した時点の判定とそれより後の追記だけを持つこと</summary>
    [Test]
    public async Task Restart_drops_the_earlier_entries_and_keeps_appending()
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
            journal.Restart(
                fixture.Request(
                    (0, SnapshotFixture.Pending),
                    (1, new MutantVerdict.TimedOut()),
                    (2, SnapshotFixture.Pending)
                )
            );
            journal.Append(new MutantId(2), new MutantVerdict.Survived());
        }

        await Assert
            .That(fixture.Inherit(snapshots))
            .IsEquivalentTo(
                new Dictionary<MutantId, MutantVerdict>
                {
                    [new MutantId(1)] = new MutantVerdict.TimedOut(),
                    [new MutantId(2)] = new MutantVerdict.Survived(),
                }
            );
    }

    /// <summary>file を他の保持と共有せずに開けるか</summary>
    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>追記の記録の行数</summary>
    private static int LineCount(SnapshotFixture fixture) =>
        File.ReadAllLines(fixture.JournalPath).Length;
}
