

using Mutation.Infrastructure;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>完全一致短絡の判定と再構築の検査</summary>
public sealed class SnapshotReconstructionFacts
{
    /// <summary>指紋と assembly hash が全て一致したときだけ完全一致になること</summary>
    [Test]
    public async Task Full_match_requires_fingerprint_and_hashes()
    {
        using var files = new AssemblyFiles();
        var (testAssembly, mutatedAssembly) = files;
        var document = Document(testAssembly, mutatedAssembly) with { CompilationFingerprint = "fp" };
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, "fp", testAssembly, mutatedAssembly)).IsTrue();
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, "other", testAssembly, mutatedAssembly)).IsFalse();
        await Assert.That(SnapshotReconstruction.IsFullMatch(null, "fp", testAssembly, mutatedAssembly)).IsFalse();
        await File.AppendAllTextAsync(mutatedAssembly, "x");
        await Assert.That(SnapshotReconstruction.IsFullMatch(document, "fp", testAssembly, mutatedAssembly)).IsFalse();
    }

    /// <summary>保存から変異とその判定が採番順に組み立て直されること</summary>
    [Test]
    public async Task Rebuild_restores_mutants_and_verdicts()
    {
        using var files = new AssemblyFiles();
        var (testAssembly, mutatedAssembly) = files;
        var document = Document(testAssembly, mutatedAssembly);
        var result = SnapshotReconstruction.Rebuild(document, "Target");
        await Assert.That(result.Mutants.Count).IsEqualTo(2);
        await Assert.That(result.Verdicts[new MutantId(0)] is MutantVerdict.Killed { KillerTest: "t1" }).IsTrue();
        await Assert.That(result.Verdicts[new MutantId(1)] is MutantVerdict.Survived).IsTrue();
        await Assert.That(result.Tests.Count).IsEqualTo(1);
        await Assert.That(result.Mutants[0].Span.Line).IsEqualTo(1);
    }

    /// <summary>一時 directory に置いた、完全一致の判定が hash を読むテスト assembly と変異 assembly</summary>
    private sealed class AssemblyFiles : IDisposable
    {
        /// <summary>この環境の一時 directory</summary>
        private readonly string directory = Directory.CreateTempSubdirectory("snapshot-facts").FullName;

        /// <summary>二つの assembly の書き込み</summary>
        public AssemblyFiles()
        {
            File.WriteAllText(Path.Combine(directory, "Tests.dll"), "tests");
            File.WriteAllText(Path.Combine(directory, "Target.dll"), "mutated");
        }

        /// <summary>二つの assembly の絶対 path への分解</summary>
        /// <param name="testAssembly">テスト assembly の絶対 path</param>
        /// <param name="mutatedAssembly">変異 assembly の絶対 path</param>
        public void Deconstruct(out string testAssembly, out string mutatedAssembly)
        {
            testAssembly = Path.Combine(directory, "Tests.dll");
            mutatedAssembly = Path.Combine(directory, "Target.dll");
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(directory, recursive: true);
    }

    private static SnapshotDocument Document(string testAssembly, string mutatedAssembly) =>
        new(
            SnapshotStore.HashOf(testAssembly),
            CompilationFingerprint: null,
            SnapshotStore.HashOf(mutatedAssembly),
            CompileErrorIds: [],
            Tests: [new SnapshotTest("t-0", "t0", 1, true, 10)],
            AmbientMutants: [],
            new Dictionary<string, SnapshotFile>(StringComparer.Ordinal)
            {
                ["a.cs"] = new(
                    "hash",
                    [
                        new SnapshotMutant("op", 1, 1, 1, 5, "a - b", "Killed", "t1", "a + b", false, [0], []),
                        new SnapshotMutant("op", 2, 1, 2, 5, "a * b", "Survived", null, "a + b", false, [0], []),
                    ]
                ),
            }
        );
}
