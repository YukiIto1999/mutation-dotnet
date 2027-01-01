using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>一つのソースの変異を記した前回の保存と今回の入力(前回の判定の継承の検査用)</summary>
/// <remarks>継承は file を読まないので実 file を持たない構成</remarks>
internal static class ReuseFixture
{
    /// <summary>変異対象のソースの絶対 path</summary>
    public const string SourcePath = "/work/Target.cs";

    /// <summary>build し直す全 project の入力の同一性(前回と今回に共通)</summary>
    private const string Replay = "replay";

    /// <summary>前回と今回に共通する再利用の同一性</summary>
    public static ReuseIdentity Identity { get; } =
        new("closure", "fingerprint", Result.Succeeded(Replay));

    /// <summary>対象のソースの変異(唯一の違いは連番)</summary>
    /// <param name="id">変異の連番</param>
    /// <returns>"a + b" を "a - b" へ置き換える変異</returns>
    public static Mutant Mutant(int id) =>
        new(
            new MutantId(id),
            "op",
            SourcePath,
            new SourceSpan(1, 1, 1, 5),
            "a + b",
            "a - b",
            false
        );

    /// <summary>変異一件の前回の保存(名簿の先頭のテストだけが被覆)</summary>
    /// <param name="status">判定の名前</param>
    /// <param name="killedBy">検出したテスト</param>
    /// <param name="replacement">置換後の式</param>
    /// <returns>保存した変異</returns>
    public static SnapshotMutant Saved(
        string status,
        string? killedBy,
        string replacement = "a - b"
    ) => new("op", 1, 1, 1, 5, replacement, status, killedBy, "a + b", false, CoveringTests: [0]);

    /// <summary>対象のソースの前回の保存(元で通るテストは一件)</summary>
    /// <param name="mutants">対象のソースについて保存した変異の全件</param>
    /// <returns>前回の保存</returns>
    public static SnapshotDocument Document(params SnapshotMutant[] mutants) =>
        new(
            CompilationFingerprint: null,
            Tests: [new SnapshotTest("test-0", "t0", 1)],
            new Dictionary<string, IReadOnlyList<SnapshotMutant>>(StringComparer.Ordinal)
            {
                [SourcePath] = mutants,
            },
            Identity.Closure,
            Replay
        );

    /// <summary>どちらも元で通るテスト二件を観測した場合の継承の入力</summary>
    /// <param name="mutants">今回の全変異</param>
    /// <param name="coverage">今回の被覆(不在なら <see cref="Coverage"/>)</param>
    /// <returns>継承の入力</returns>
    public static InheritanceQuery Query(
        IReadOnlyList<Mutant> mutants,
        CoverageMap? coverage = null
    ) =>
        new(
            "snapshot.json",
            Result.Succeeded(Identity),
            mutants,
            new BaselineProfile(
                [
                    new TestCaseInfo(new TestIndex(0), "t0", 1),
                    new TestCaseInfo(new TestIndex(1), "t1", 1),
                ],
                new TestRoster(["test-0", "test-1"], [0, 0]),
                coverage ?? Coverage(),
                1
            )
        );

    /// <summary>連番 0 と 1 の変異を名簿の先頭のテストだけが被覆する被覆</summary>
    /// <returns>変異からテストへの対応</returns>
    public static CoverageMap Coverage() =>
        new(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(0)] = [new TestIndex(0)],
                [new MutantId(1)] = [new TestIndex(0)],
            },
            new HashSet<MutantId>(),
            null
        );
}
