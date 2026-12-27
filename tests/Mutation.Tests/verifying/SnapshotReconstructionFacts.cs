using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Reports;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using static Mutation.Tests.SnapshotDocuments;

namespace Mutation.Tests;

/// <summary>完全一致短絡の判定と再構築の検査</summary>
public sealed class SnapshotReconstructionFacts
{
    /// <summary>単体の source で判定した変異と、実行で決まった変異が、再構築した結果でも区別され、診断と、再現に使う鍵を保つこと</summary>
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
                            saved with
                            {
                                ReferenceKey = "key-0",
                            },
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
        await Assert.That(result.Mutants[0].ReferenceKey).IsEqualTo("key-0");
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
        SnapshotStore.Write(CoveringDocument(root), fixture.SnapshotPath);
        var rebuilt = fixture.Rebuild(new Snapshots());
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

    /// <summary>名前の同じテスト二件と、被覆の有る変異・不明な変異・名簿外を指す変異を z.cs に、被覆の無い変異を a.cs に置いた完全一致の保存</summary>
    /// <param name="root">保存した file を置く project root</param>
    private static SnapshotDocument CoveringDocument(string root)
    {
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
        return Document() with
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
    }
}
