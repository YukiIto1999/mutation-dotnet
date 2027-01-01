using System.Collections.ObjectModel;

namespace Mutation.Domain;

/// <summary>変異とそれを実行するテストの対応表</summary>
/// <param name="TestsByMutant">変異の連番から被覆するテスト連番集合への対応</param>
/// <param name="AmbientMutants">個々のテストに帰属させない観測で実行を確認した変異の連番集合</param>
/// <param name="StaticTestsByMutant">変異の連番からその static 初期化を引き起こしたテスト連番集合への対応</param>
public sealed record CoverageMap(
    IReadOnlyDictionary<MutantId, IReadOnlyList<TestIndex>> TestsByMutant,
    IReadOnlySet<MutantId> AmbientMutants,
    IReadOnlyDictionary<MutantId, IReadOnlyList<TestIndex>>? StaticTestsByMutant
)
{
    /// <summary>どの変異の被覆も持たない対応表</summary>
    public static CoverageMap None { get; } =
        new(
            ReadOnlyDictionary<MutantId, IReadOnlyList<TestIndex>>.Empty,
            ReadOnlySet<MutantId>.Empty,
            null
        );

    /// <summary>基準実行で被覆を観測できなかった変異の集合</summary>
    public IReadOnlySet<MutantId>? UnknownMutants { get; init; }

    /// <summary>変異の static 初期化を引き起こしたテスト連番の列挙</summary>
    /// <param name="mutantId">対象の変異の連番</param>
    /// <returns>引き起こしたテストの連番(なければ空)</returns>
    public IReadOnlyList<TestIndex> TriggeringTests(MutantId mutantId) =>
        StaticTestsByMutant is { } byMutant && byMutant.TryGetValue(mutantId, out var tests)
            ? tests
            : [];

    /// <summary>変異を被覆するテスト連番の列挙</summary>
    /// <param name="mutantId">対象の変異の連番</param>
    /// <returns>被覆するテストの連番(被覆がなければ空)</returns>
    public IReadOnlyList<TestIndex> CoveringTests(MutantId mutantId) =>
        TestsByMutant.TryGetValue(mutantId, out var tests) ? tests : [];

    /// <summary>被覆の証拠を報告できる変異のテスト連番</summary>
    /// <param name="mutantId">対象の変異の連番</param>
    /// <returns>
    /// 観測で被覆がなければ空の列
    /// 観測がなければ不在
    /// </returns>
    public IReadOnlyList<TestIndex>? ObservedCoveringTests(MutantId mutantId) =>
        UnknownMutants?.Contains(mutantId) == true ? null : CoveringTests(mutantId);

    /// <summary>個々のテストに帰属させない観測で実行を確認した変異か</summary>
    /// <param name="mutantId">対象の変異の連番</param>
    /// <returns>帰属を伴わない実行の観測があれば真</returns>
    public bool IsAmbient(MutantId mutantId) => AmbientMutants.Contains(mutantId);
}
