using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>隔離実行一件の確定結果と実行の記録</summary>
/// <param name="Verdict">変異の確定結果</param>
/// <param name="ExecutedTests">実行を始めたテスト数</param>
/// <param name="ElapsedMs">起動から確定までの所要時間</param>
/// <param name="Detection">検出行列を求めた実行での検出行列の行</param>
/// <param name="Overrun">応答の期限か常駐メモリの上限を超えて止めたときの、その上限</param>
/// <param name="WorkerCrashed">開いた worker が、上限のうちに run の応答を返さず終了したか。取り消しで止めた worker も真になるので、取り消しの有無は呼び出し側が見る</param>
public sealed record IsolationOutcome(
    MutantVerdict Verdict,
    int ExecutedTests,
    double ElapsedMs,
    DetectionRow? Detection,
    Overrun? Overrun = null,
    bool WorkerCrashed = false
);

/// <summary>変異のない対照の実行の観測</summary>
/// <param name="CompletedMs">run の所要時間。要求した全テストが成功しなかったか、待つ間に終わらなかったときは不在</param>
/// <param name="ElapsedMs">起動から終わりまでの所要時間</param>
/// <param name="Failure">worker を開けなかったか、失敗を返したか、要求した全テストを成功させなかった理由。競合による遅れではなく runner の失敗なら存在</param>
/// <param name="PeakBytes">run を終えた worker の常駐メモリの最大。測れなければ不在</param>
public sealed record ControlRun(
    double? CompletedMs,
    double ElapsedMs,
    UnjudgedCause.RunnerFailure? Failure = null,
    long? PeakBytes = null
);
