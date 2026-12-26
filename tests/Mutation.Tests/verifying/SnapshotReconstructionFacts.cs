

using System.Text.Json;
using Mutation.Infrastructure.Reports;
using Mutation.Infrastructure;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>完全一致短絡の判定と再構築の検査</summary>
public sealed class SnapshotReconstructionFacts
{
    /// <summary>指紋とテスト assembly の hash が共に一致したときだけ完全一致になること</summary>
    [Test]
    public async Task Full_match_requires_the_fingerprint_and_the_test_assembly_hash()
    {
        using var fixture = new SnapshotFixture();
        var tests = fixture.TestAssemblyPath;
        var document = Document(tests) with { CompilationFingerprint = "fp" };
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, "fp", tests)).IsTrue();
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, "other", tests)).IsFalse();
        await Assert.That(SnapshotReconstruction.IsFullMatch(document with { CompilationFingerprint = null }, null, tests)).IsFalse();
        await Assert.That(SnapshotReconstruction.IsFullMatch(null, "fp", tests)).IsFalse();
        await File.AppendAllTextAsync(tests, "x");
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, "fp", tests)).IsFalse();
    }

    /// <summary>単体の source で判定した変異と、実行で決まった変異が、再構築した結果でも区別され、診断を保つこと</summary>
    [Test]
    public async Task Rebuild_restores_the_judging_method_and_the_diagnostic()
    {
        using var fixture = new SnapshotFixture();
        var document = Document(fixture.TestAssemblyPath);
        var saved = document.Files["a.cs"].Mutants[0];
        var result = SnapshotReconstruction.Rebuild(document with
        {
            Files = new Dictionary<string, SnapshotFile>(StringComparer.Ordinal)
            {
                ["a.cs"] = new("hash",
                [
                    saved,
                    saved with { Status = "CompileError", KilledBy = null, SourceReplayed = true, Detail = "CS0019", CoveringTests = null },
                    saved with { Status = "NoCoverage", KilledBy = null, CoveringTests = [] },
                    saved with { Status = "Ignored", KilledBy = null },
                ]),
            },
        }, "Target");

        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.CompileError("CS0019"));
        await Assert.That(result.SourceMutantIds!.Select(id => id.Value)).IsEquivalentTo([1]);
        await Assert.That(result.InheritedMutantIds!.Select(id => id.Value).Order()).IsEquivalentTo([0, 1]);
    }

    /// <summary>保存から変異とその判定が採番順に組み立て直されること</summary>
    [Test]
    public async Task Rebuild_restores_mutants_and_verdicts()
    {
        using var fixture = new SnapshotFixture();
        var document = Document(fixture.TestAssemblyPath);
        var result = SnapshotReconstruction.Rebuild(document, "Target");
        await Assert.That(result.Mutants.Count).IsEqualTo(2);
        await Assert.That(result.Verdicts[new MutantId(0)] is MutantVerdict.Killed { KillerTest: "t1" }).IsTrue();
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
        var covering = new SnapshotMutant("op", 1, 1, 1, 5, "a - b", "Killed", "test-0", "a + b", CoveringTests: [1]);
        var document = Document(fixture.TestAssemblyPath) with
        {
            CompilationFingerprint = SnapshotFixture.Fingerprint,
            SchemaVersion = SnapshotStore.SchemaVersion,
            Tests = [new SnapshotTest("test-0", "Same.Name", 1, true), new SnapshotTest("test-1", "Same.Name", 1, true)],
            Files = new Dictionary<string, SnapshotFile>(StringComparer.Ordinal)
            {
                [Path.Combine(root, "z.cs")] = new(
                    "hash",
                    [covering, covering with { Line = 2, CoveringTests = null }, covering with { Line = 3, CoveringTests = [2] }]
                ),
                [Path.Combine(root, "a.cs")] = new("hash", [covering with { CoveringTests = [] }]),
            },
        };
        SnapshotStore.Write(document, fixture.SnapshotPath);
        var rebuilt = new Snapshots().TryRebuild(
            fixture.SnapshotPath, SnapshotFixture.Identity, fixture.TestAssemblyPath, "T"
        );
        await Assert.That(rebuilt).IsNotNull();

        var run = new MutationRunResult([new TargetOutcome.Completed(rebuilt!)], new PhaseTimings(0, 0, 0, 0, 0, 0));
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
        using var journal = snapshots.Begin(fixture.Request((0, SnapshotFixture.Pending), (1, SnapshotFixture.Pending), (2, SnapshotFixture.Pending)));
        journal.Commit(fixture.Request((0, new MutantVerdict.Killed("a")), (1, new MutantVerdict.Survived()), (2, new MutantVerdict.TimedOut())));
        var narrowed = SnapshotFixture.Identity with { Fingerprint = "narrower-scope" };

        var rebuilt = snapshots.TryRebuild(fixture.SnapshotPath, narrowed, fixture.TestAssemblyPath, SnapshotFixture.TargetName);
        var inherited = snapshots.Inherit(fixture.Query(narrowed));

        await Assert.That(rebuilt).IsNull();
        await Assert.That(inherited.Keys.Select(id => id.Value).Order().ToArray()).IsEquivalentTo([0, 1, 2]);
    }

    /// <summary>再利用の同一性を示せない走行が、全件を確定した保存からも、何も再構築も継承もしないこと</summary>
    [Test]
    public async Task Without_an_identity_a_complete_snapshot_is_neither_rebuilt_nor_inherited()
    {
        using var fixture = new SnapshotFixture();
        var snapshots = new Snapshots();
        using var journal = snapshots.Begin(fixture.Request((0, SnapshotFixture.Pending), (1, SnapshotFixture.Pending), (2, SnapshotFixture.Pending)));
        journal.Commit(fixture.Request((0, new MutantVerdict.Killed("a")), (1, new MutantVerdict.Survived()), (2, new MutantVerdict.TimedOut())));

        var rebuilt = snapshots.TryRebuild(fixture.SnapshotPath, identity: null, fixture.TestAssemblyPath, SnapshotFixture.TargetName);
        var inherited = snapshots.Inherit(fixture.Query(null));

        await Assert.That(rebuilt).IsNull();
        await Assert.That(inherited).IsEmpty();
    }

    /// <summary>一つのファイルに、検出と生存の変異を一件ずつ持つ保存の内容</summary>
    private static SnapshotDocument Document(string testAssembly) =>
        new(
            SnapshotStore.HashOf(testAssembly),
            CompilationFingerprint: null,
            Tests: [new SnapshotTest("t-0", "t0", 1, true)],
            new Dictionary<string, SnapshotFile>(StringComparer.Ordinal)
            {
                ["a.cs"] = new(
                    "hash",
                    [
                        new SnapshotMutant("op", 1, 1, 1, 5, "a - b", "Killed", "t1", "a + b", false, [0]),
                        new SnapshotMutant("op", 2, 1, 2, 5, "a * b", "Survived", null, "a + b", false, [0]),
                    ]
                ),
            }
        );
}
