using System.Text.Json;
using System.Text.Json.Nodes;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Assertions.Enums;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>保存の書き出しと読み戻しの検査</summary>
public sealed class SnapshotStoreFacts
{
    /// <summary>
    /// 書き出し先の directory が無ければ作って保存を書き出すこと
    /// 書き出した保存を読み戻せること
    /// </summary>
    [Test]
    public async Task Write_creates_the_missing_directories_and_the_snapshot_reads_back()
    {
        using var fixture = new SnapshotFixture();
        var path = Path.Combine(
            Path.GetDirectoryName(fixture.SnapshotPath)!,
            "deeper",
            "snapshot.json"
        );

        SnapshotStore.Write(DescribeAll(fixture, new MutantVerdict.Survived()), path);

        var loaded = SnapshotStore.Load(path);
        await Assert.That(loaded).IsNotNull();
        await Assert
            .That(loaded!.Files[fixture.SourcePath].Select(mutant => mutant.Status).ToArray())
            .IsEquivalentTo(["Survived", "Survived", "Survived"]);
    }

    /// <summary>保存を書き直しても前の保存を開いていた読み手には前の保存がそのまま読めること</summary>
    [Test]
    public async Task Write_leaves_a_reader_of_the_earlier_snapshot_with_the_whole_earlier_content()
    {
        using var fixture = new SnapshotFixture();
        SnapshotStore.Write(
            DescribeAll(fixture, new MutantVerdict.Survived()),
            fixture.SnapshotPath
        );
        var earlier = await File.ReadAllTextAsync(fixture.SnapshotPath);
        using var reader = new FileStream(
            fixture.SnapshotPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );

        SnapshotStore.Write(
            DescribeAll(fixture, new MutantVerdict.TimedOut()),
            fixture.SnapshotPath
        );

        using var text = new StreamReader(reader);
        await Assert.That(await text.ReadToEndAsync()).IsEqualTo(earlier);
    }

    /// <summary>判定を確定できなかった変異を持つ保存が全体の再構築を許す生成入力の指紋を持たないこと</summary>
    /// <param name="settled">全変異の判定が確定したか</param>
    /// <param name="fingerprint">保存が持つ指紋</param>
    [Test]
    [Arguments(true, SnapshotFixture.Fingerprint)]
    [Arguments(false, null)]
    public async Task Only_a_settled_run_saves_the_fingerprint(bool settled, string? fingerprint)
    {
        using var fixture = new SnapshotFixture();
        var verdict = settled ? new MutantVerdict.Survived() : SnapshotFixture.Pending;

        var document = SnapshotStore.Describe(
            fixture.Request([.. fixture.Mutants.Select(mutant => (mutant.Id.Value, verdict))])
        );

        await Assert.That(document.CompilationFingerprint).IsEqualTo(fingerprint);
    }

    /// <summary>元の名簿に無いテストは名簿の後に続けて保存し元の名簿の件数を区別し単体の source で判定した変異の被覆は未観測とすること</summary>
    [Test]
    public async Task Added_tests_follow_the_observed_roster_and_replayed_mutants_have_no_coverage()
    {
        using var fixture = new SnapshotFixture();
        var request = fixture.Request(
            (0, new MutantVerdict.Survived()),
            (1, new MutantVerdict.Survived()),
            (2, new MutantVerdict.Survived())
        ) with
        {
            SourceReplayed = new HashSet<MutantId> { new(1) },
            AddedTests = [new TestCaseInfo(new TestIndex(1), "Calc.Added", 2, "added-id")],
        };

        var document = SnapshotStore.Describe(request);

        await Assert
            .That(document.Tests)
            .IsEquivalentTo(
                [
                    new SnapshotTest("test-0", SnapshotFixture.TestName, 1),
                    new SnapshotTest("added-id", "Calc.Added", 2),
                ],
                CollectionOrdering.Matching
            );
        await Assert.That(document.BaselineTests).IsEqualTo(1);
        var saved = document.Files[fixture.SourcePath];
        await Assert
            .That(saved.Select(mutant => mutant.CoveringTests?.Count))
            .IsEquivalentTo([1, null, (int?)1], CollectionOrdering.Matching);
        await Assert
            .That(saved.Select(mutant => mutant.SourceReplayed))
            .IsEquivalentTo([false, true, false], CollectionOrdering.Matching);
    }

    /// <summary>
    /// 判定を確定できなかった変異を持つ保存も入力の閉包の同一性を持つこと
    /// 止まった走行の続きを同じ入力にだけ許すため
    /// </summary>
    [Test]
    public async Task A_save_with_an_unjudged_mutant_still_carries_the_closure_identity()
    {
        using var fixture = new SnapshotFixture();

        var document = DescribeAll(fixture, SnapshotFixture.Pending);

        await Assert.That(document.ClosureIdentity).IsEqualTo(SnapshotFixture.ClosureIdentity);
    }

    /// <summary>判定が全て確定した保存が再利用の同一性として全体の指紋と閉包の同一性の両方を持つこと</summary>
    [Test]
    public async Task A_save_of_settled_verdicts_carries_both_keys_of_the_identity()
    {
        using var fixture = new SnapshotFixture();

        var document = DescribeAll(fixture, new MutantVerdict.Killed("t"));

        await Assert.That(document.CompilationFingerprint).IsEqualTo(SnapshotFixture.Fingerprint);
        await Assert.That(document.ClosureIdentity).IsEqualTo(SnapshotFixture.ClosureIdentity);
    }

    /// <summary>再利用の同一性を持たない走行の保存がどちらの鍵も持たず根拠にならないこと</summary>
    [Test]
    public async Task A_save_without_an_identity_carries_neither_key()
    {
        using var fixture = new SnapshotFixture();

        var document = DescribeAll(
            fixture,
            new MutantVerdict.Killed("t"),
            UnverifiedInputs.Identity
        );

        await Assert.That(document.CompilationFingerprint).IsNull();
        await Assert.That(document.ClosureIdentity).IsNull();
    }

    /// <summary>入力の閉包の同一性を示す項を持たない前の版の保存が読めて継承の根拠にはならないこと</summary>
    [Test]
    public async Task A_save_written_before_closure_identities_loads_without_one_and_inherits_nothing()
    {
        using var fixture = new SnapshotFixture();
        SnapshotStore.Write(
            DescribeAll(fixture, new MutantVerdict.Killed("t")),
            fixture.SnapshotPath
        );
        var written = JsonNode.Parse(await File.ReadAllTextAsync(fixture.SnapshotPath))!.AsObject();
        written.Remove("closureIdentity");
        await File.WriteAllTextAsync(fixture.SnapshotPath, written.ToJsonString());

        var loaded = SnapshotStore.Load(fixture.SnapshotPath);
        var inherited = fixture.Inherit(new Snapshots());

        await Assert.That(loaded).IsNotNull();
        await Assert.That(loaded!.ClosureIdentity).IsNull();
        await Assert.That(inherited).IsEmpty();
    }

    /// <summary>
    /// 保存が今の版を持つこと
    /// 版の項を持たない保存か違う版の保存は読まず継承も前回の検出テストの手がかりも与えないこと
    /// </summary>
    /// <param name="version">書き換える版(項を取り除くなら不在)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(null)]
    [Arguments(1)]
    [Arguments(SnapshotStore.SchemaVersion + 1)]
    public async Task A_save_of_another_schema_version_is_neither_loaded_nor_inherited(int? version)
    {
        using var fixture = new SnapshotFixture();
        SnapshotStore.Write(
            DescribeAll(fixture, new MutantVerdict.Killed("t")),
            fixture.SnapshotPath
        );
        var current = SnapshotStore.Load(fixture.SnapshotPath);
        var written = JsonNode.Parse(await File.ReadAllTextAsync(fixture.SnapshotPath))!.AsObject();
        written.Remove("schemaVersion");
        if (version is { } other)
        {
            written["schemaVersion"] = other;
        }

        await File.WriteAllTextAsync(fixture.SnapshotPath, written.ToJsonString());
        var snapshots = new Snapshots();

        await Assert.That(current?.SchemaVersion).IsEqualTo(SnapshotStore.SchemaVersion);
        await Assert.That(SnapshotStore.Load(fixture.SnapshotPath)).IsNull();
        await Assert.That(fixture.Inherit(snapshots)).IsEmpty();
        await Assert.That(snapshots.PriorKillers(fixture.SnapshotPath, fixture.Mutants)).IsEmpty();
        await Assert.That(fixture.Rebuild(snapshots)).IsNull();
    }

    /// <summary>止まった走行の記録が違う版ならそれより古い保存へ戻らず何も読まないこと</summary>
    [Test]
    public async Task A_journal_of_another_schema_version_does_not_fall_back_to_the_older_save()
    {
        using var fixture = new SnapshotFixture();
        SnapshotStore.Write(
            DescribeAll(fixture, new MutantVerdict.Killed("t")),
            fixture.SnapshotPath
        );
        var begin = JsonNode
            .Parse(
                JsonSerializer.Serialize(
                    new { begin = DescribeAll(fixture, SnapshotFixture.Pending) },
                    Web
                )
            )!
            .AsObject();
        begin["begin"]!.AsObject()["schemaVersion"] = SnapshotStore.SchemaVersion - 1;
        await File.WriteAllTextAsync(fixture.JournalPath, begin.ToJsonString() + "\n");

        await Assert.That(SnapshotStore.Load(fixture.SnapshotPath)).IsNull();
    }

    /// <summary>保存と記録の JSON の書式</summary>
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>全変異が同じ判定の保存の内容(再利用の同一性はこの環境の対)</summary>
    private static SnapshotDocument DescribeAll(SnapshotFixture fixture, MutantVerdict verdict) =>
        DescribeAll(fixture, verdict, Result.Succeeded(SnapshotFixture.Identity));

    /// <summary>全変異が同じ判定で指定の再利用の同一性を添えた保存の内容</summary>
    private static SnapshotDocument DescribeAll(
        SnapshotFixture fixture,
        MutantVerdict verdict,
        Result<ReuseIdentity, UnverifiedInput> identity
    ) =>
        SnapshotStore.Describe(
            fixture.Request([.. fixture.Mutants.Select(mutant => (mutant.Id.Value, verdict))]) with
            {
                Identity = identity,
            }
        );
}
