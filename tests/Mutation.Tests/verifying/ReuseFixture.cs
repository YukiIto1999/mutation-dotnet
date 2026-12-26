using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;

namespace Mutation.Tests;

/// <summary>前回の判定の継承の検査に使う、一時 directory に置いたソースとテスト assembly、それを記した前回の保存、今回の入力</summary>
internal sealed class ReuseFixture : IDisposable
{
    /// <summary>この環境の一時 directory</summary>
    private readonly string directory = Directory.CreateTempSubdirectory("mutation-tests-").FullName;

    /// <summary>ソースとテスト assembly の書き込み</summary>
    public ReuseFixture()
    {
        File.WriteAllText(SourcePath, "class C { int M(int a, int b) => a + b; }");
        File.WriteAllText(TestAssemblyPath, "dll");
    }

    /// <summary>変異対象のソースの絶対 path</summary>
    public string SourcePath => Path.Combine(directory, "Target.cs");

    /// <summary>テスト assembly の絶対 path</summary>
    public string TestAssemblyPath => Path.Combine(directory, "Tests.dll");

    /// <summary>前回と今回に共通する再利用の同一性</summary>
    public static ReuseIdentity Identity { get; } = new("closure", "fingerprint");

    /// <summary>連番だけが違う、対象のソースの変異</summary>
    /// <param name="id">変異の連番</param>
    /// <returns>"a + b" を "a - b" へ置き換える変異</returns>
    public Mutant Mutant(int id) => new(new MutantId(id), "op", SourcePath, new SourceSpan(1, 1, 1, 5), "a + b", "a - b", false);

    /// <summary>変異一件の前回の保存。名簿の先頭のテストだけが被覆する</summary>
    /// <param name="status">判定の名前</param>
    /// <param name="killedBy">検出したテスト</param>
    /// <param name="replacement">置換後の式</param>
    /// <returns>保存した変異</returns>
    public static SnapshotMutant Saved(string status, string? killedBy, string replacement = "a - b") =>
        new("op", 1, 1, 1, 5, replacement, status, killedBy, "a + b", false, CoveringTests: [0]);

    /// <summary>今のソースとテスト assembly を記した、元で通るテスト一件の前回の保存</summary>
    /// <param name="mutants">対象のソースの、保存した変異の全件</param>
    /// <returns>前回の保存</returns>
    public SnapshotDocument Document(params SnapshotMutant[] mutants) =>
        new(
            SnapshotStore.HashOf(TestAssemblyPath),
            CompilationFingerprint: null,
            Tests: [new SnapshotTest("test-0", "t0", 1, true)],
            new Dictionary<string, SnapshotFile>(StringComparer.Ordinal) { [SourcePath] = new(SnapshotStore.HashOf(SourcePath), mutants) },
            ClosureIdentity: Identity.Closure
        );

    /// <summary>どちらも元で通るテスト二件の観測の下での、継承の入力</summary>
    /// <param name="mutants">今回の全変異</param>
    /// <param name="coverage">今回の被覆。不在なら <see cref="Coverage"/></param>
    /// <returns>継承の入力</returns>
    public InheritanceQuery Query(IReadOnlyList<Mutant> mutants, CoverageMap? coverage = null) =>
        new("snapshot.json", Identity, mutants, TestAssemblyPath, new BaselineProfile(
            [new TestCaseInfo(new TestIndex(0), "t0", 1, true), new TestCaseInfo(new TestIndex(1), "t1", 1, true)],
            new TestRoster(["test-0", "test-1"], [0, 0]), coverage ?? Coverage(), 1));

    /// <summary>連番 0 と 1 の変異を、名簿の先頭のテストだけが被覆する被覆</summary>
    /// <returns>変異からテストへの対応</returns>
    public static CoverageMap Coverage() =>
        new(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>> { [new MutantId(0)] = [new TestIndex(0)], [new MutantId(1)] = [new TestIndex(0)] },
            new HashSet<MutantId>(),
            null
        );

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(directory, recursive: true);
}
