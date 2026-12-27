namespace Mutation.Domain;

/// <summary>変異一件の検出行列の一行</summary>
/// <param name="Planned">実行を求めたテストの実行順の連番</param>
/// <param name="Failed">変異の活性下で失敗したテストの観測順の連番</param>
/// <param name="NotRun">結果を観測できなかったテストの実行順の連番</param>
public sealed record DetectionRow(
    IReadOnlyList<TestIndex> Planned,
    IReadOnlyList<TestIndex> Failed,
    IReadOnlyList<TestIndex> NotRun
)
{
    /// <summary>行の検出証拠を取得できなかった suite の名前</summary>
    public IReadOnlyList<string> MissingSuites { get; init; } = [];

    /// <summary>この行を代表する実行の最終応答の欠落</summary>
    public bool MissingFinal { get; init; }

    /// <summary>再試行ごとに区別した最終応答のない途中観測</summary>
    public IReadOnlyList<InterruptedMatrixRun> InterruptedRuns { get; init; } = [];

    /// <summary>実行を求めた全テストの結果を観測したか</summary>
    public bool IsComplete => !MissingFinal && NotRun.Count == 0 && MissingSuites.Count == 0;
}

/// <summary>最終応答を待たずに受理した一回の隔離実行の結果</summary>
/// <param name="RunId">worker への要求の識別子</param>
/// <param name="Passed">結果が成功だったテストの連番</param>
/// <param name="Failed">到達を確認した実行で失敗したテストの連番</param>
public sealed record InterruptedMatrixRun(
    Guid RunId,
    IReadOnlyList<TestIndex> Passed,
    IReadOnlyList<TestIndex> Failed
);
