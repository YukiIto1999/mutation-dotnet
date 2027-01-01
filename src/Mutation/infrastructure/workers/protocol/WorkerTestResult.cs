using System.Text.Json.Serialization;

namespace Mutation.Protocol;

/// <summary>baseline で観測した一テストの結果</summary>
/// <param name="Id">テストの一意識別子</param>
/// <param name="Name">テストの表示名</param>
/// <param name="Ms">実行の所要時間</param>
/// <param name="Status">baseline の結果の種別(WorkerContract の Status 値のいずれか)</param>
/// <param name="Hits">実行中に観測した変異の連番(一括対照では空)</param>
/// <param name="ProbeCount">実行中の probe 呼び出し回数(一括対照では 0)</param>
/// <param name="StaticHits">実行中に static 初期化の区間で観測した変異の連番(一括対照では空)</param>
/// <param name="Failure">失敗したときの種別・例外の型と message・stack trace の先頭(成功や未実行では不在)</param>
public sealed record WorkerTestResult(
    string Id,
    string Name,
    double Ms,
    string Status,
    IReadOnlyList<int> Hits,
    long ProbeCount,
    IReadOnlyList<int> StaticHits,
    string? Failure = null
)
{
    /// <summary>成功を観測したか</summary>
    [JsonIgnore]
    public bool Passed => Status == WorkerContract.StatusPassed;
}
