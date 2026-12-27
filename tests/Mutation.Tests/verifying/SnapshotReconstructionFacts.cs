using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Reports;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>完全一致短絡の判定と再構築の検査</summary>
public sealed class SnapshotReconstructionFacts
{
    /// <summary>保存と今回の全体の指紋が共に有り、一致したときだけ完全一致になること</summary>
    [Test]
    public async Task Full_match_requires_the_same_known_fingerprint()
    {
        var document = Document() with { CompilationFingerprint = SnapshotFixture.Fingerprint };

        await Assert
            .That(SnapshotReconstruction.IsFullMatch(document, SnapshotFixture.Identity))
            .IsTrue();
        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(
                    document,
                    SnapshotFixture.Identity with
                    {
                        Fingerprint = "other",
                    }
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
                    null
                )
            )
            .IsFalse();
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, null)).IsFalse();
        await Assert
            .That(SnapshotReconstruction.IsFullMatch(null, SnapshotFixture.Identity))
            .IsFalse();
    }

    /// <summary>単体の source で判定した変異を持つ保存は、build し直す全 project の入力も一致すると示せるときだけ完全一致になり、持たない保存はそれによらないこと</summary>
    /// <param name="replayed">保存に単体の source で判定した変異があるか</param>
    /// <param name="saved">保存が持つ同一性。確かめられなかった保存は不在</param>
    /// <param name="current">今回の同一性。確かめられなければ不在</param>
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
            Files = Saved(("a.cs", [mutants[0], mutants[1] with { SourceReplayed = replayed }])),
        };

        await Assert
            .That(
                SnapshotReconstruction.IsFullMatch(
                    document,
                    SnapshotFixture.Identity with
                    {
                        Replay = current,
                    }
                )
            )
            .IsEqualTo(matches);
    }

    /// <summary>単体の source で判定した変異と、実行で決まった変異が、再構築した結果でも区別され、診断を保つこと</summary>
    [Test]
    public async Task Rebuild_restores_the_judging_method_and_the_diagnostic()
    {
        var document = Document();
        var saved = document.Files["a.cs"][0];
        var result = SnapshotReconstruction.Rebuild(
            document with
            {
                Files = Saved(
                    (
                        "a.cs",
                        [
                            saved,
                            saved with
                            {
                                Status = "CompileError",
                                KilledBy = null,
                                SourceReplayed = true,
                                Detail = "CS0019",
                                CoveringTests = null,
                            },
                            saved with
                            {
                                Status = "NoCoverage",
                                KilledBy = null,
                                CoveringTests = [],
                            },
                            saved with
                            {
                                Status = "Ignored",
                                KilledBy = null,
                            },
                        ]
                    )
                ),
            },
            "Target"
        );

        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(new MutantVerdict.CompileError("CS0019"));
        await Assert.That(result.SourceMutantIds!.Select(id => id.Value)).IsEquivalentTo([1]);
        await Assert
            .That(result.InheritedMutantIds!.Select(id => id.Value).Order())
            .IsEquivalentTo([0, 1]);
    }

    /// <summary>保存から変異とその判定が採番順に組み立て直されること</summary>
    [Test]
    public async Task Rebuild_restores_mutants_and_verdicts()
    {
        var document = Document();
        var result = SnapshotReconstruction.Rebuild(document, "Target");
        await Assert.That(result.Mutants.Count).IsEqualTo(2);
        await Assert
            .That(result.Verdicts[new MutantId(0)] is MutantVerdict.Killed { KillerTest: "t1" })
            .IsTrue();
        await Assert.That(result.Verdicts[new MutantId(1)] is MutantVerdict.Survived).IsTrue();
        await Assert.That(result.Tests.Count).IsEqualTo(1);
        await Assert.That(result.Mutants[0].Span.Line).IsEqualTo(1);
    }

    /// <summary>完全一致した報告で保存済みの被覆だけが採番後の変異に帰属すること</summary>
    [Test]
    public async Task A_cache_hit_reports_only_persisted_coverage_on_the_rebuilt_mutant_ids()
    {
        using var fixture = new SnapshotFixture();
        var root = Path.GetDirectoryName(fixture.SourcePath)!;
        var covering = new SnapshotMutant(
            "op",
            1,
            1,
            1,
            5,
            "a - b",
            "Killed",
            "test-0",
            "a + b",
            CoveringTests: [1]
        );
        var document = Document() with
        {
            CompilationFingerprint = SnapshotFixture.Fingerprint,
            SchemaVersion = SnapshotStore.SchemaVersion,
            Tests =
            [
                new SnapshotTest("test-0", "Same.Name", 1),
                new SnapshotTest("test-1", "Same.Name", 1),
            ],
            Files = Saved(
                (
                    Path.Combine(root, "z.cs"),
                    [
                        covering,
                        covering with
                        {
                            Line = 2,
                            CoveringTests = null,
                        },
                        covering with
                        {
                            Line = 3,
                            CoveringTests = [2],
                        },
                    ]
                ),
                (Path.Combine(root, "a.cs"), [covering with { CoveringTests = [] }])
            ),
        };
        SnapshotStore.Write(document, fixture.SnapshotPath);
        var rebuilt = new Snapshots().TryRebuild(
            fixture.SnapshotPath,
            SnapshotFixture.Identity,
            "T"
        );
        await Assert.That(rebuilt).IsNotNull();

        var run = new MutationRunResult(
            [new TargetOutcome.Completed(rebuilt!)],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );
        var path = Path.ChangeExtension(fixture.SnapshotPath, ".report.json");
        StrykerReport.Write(run, root, path);
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var files = report.RootElement.GetProperty("files");
        var first = files.GetProperty("a.cs").GetProperty("mutants")[0];
        var later = files.GetProperty("z.cs").GetProperty("mutants");
        await Assert.That(first.GetProperty("id").GetString()).IsEqualTo("T:0");
        await Assert.That(first.GetProperty("coveredBy").GetArrayLength()).IsEqualTo(0);
        await Assert.That(later[0].GetProperty("id").GetString()).IsEqualTo("T:1");
        await Assert.That(later[0].GetProperty("coveredBy")[0].GetString()).IsEqualTo("test-1");
        await Assert.That(later[1].TryGetProperty("coveredBy", out _)).IsFalse();
        await Assert.That(later[2].TryGetProperty("coveredBy", out _)).IsFalse();
        await Assert.That(later[1].GetProperty("killedBy")[0].GetString()).IsEqualTo("test-0");
    }

    /// <summary>閉包の同一性が同じで全体の指紋だけが違う走行が、判定を継承しても、全体を再構築しないこと</summary>
    /// <remarks>差分運用の範囲だけが違う走行がこれにあたる。対のうち、閉包の同一性が変異ごとの継承を、全体の指紋が全体の再構築を決める</remarks>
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
        var narrowed = SnapshotFixture.Identity with { Fingerprint = "narrower-scope" };

        var rebuilt = snapshots.TryRebuild(
            fixture.SnapshotPath,
            narrowed,
            SnapshotFixture.TargetName
        );
        var inherited = snapshots.Inherit(fixture.Query(narrowed));

        await Assert.That(rebuilt).IsNull();
        await Assert
            .That(inherited.Keys.Select(id => id.Value).Order().ToArray())
            .IsEquivalentTo([0, 1, 2]);
    }

    /// <summary>再利用の同一性を示せない走行が、全件を確定した保存からも、何も再構築も継承もしないこと</summary>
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

        var rebuilt = snapshots.TryRebuild(
            fixture.SnapshotPath,
            identity: null,
            SnapshotFixture.TargetName
        );
        var inherited = snapshots.Inherit(fixture.Query(null));

        await Assert.That(rebuilt).IsNull();
        await Assert.That(inherited).IsEmpty();
    }

    /// <summary>一つのファイルに、検出と生存の変異を一件ずつ持つ保存の内容</summary>
    private static SnapshotDocument Document() =>
        new(
            CompilationFingerprint: null,
            Tests: [new SnapshotTest("t-0", "t0", 1)],
            Saved(
                (
                    "a.cs",
                    [
                        new SnapshotMutant(
                            "op",
                            1,
                            1,
                            1,
                            5,
                            "a - b",
                            "Killed",
                            "t1",
                            "a + b",
                            false,
                            [0]
                        ),
                        new SnapshotMutant(
                            "op",
                            2,
                            1,
                            2,
                            5,
                            "a * b",
                            "Survived",
                            null,
                            "a + b",
                            false,
                            [0]
                        ),
                    ]
                )
            )
        );

    /// <summary>file ごとの、保存した変異の並び</summary>
    private static Dictionary<string, IReadOnlyList<SnapshotMutant>> Saved(
        params (string Path, SnapshotMutant[] Mutants)[] files
    ) =>
        files.ToDictionary(
            file => file.Path,
            IReadOnlyList<SnapshotMutant> (file) => file.Mutants,
            StringComparer.Ordinal
        );
}
