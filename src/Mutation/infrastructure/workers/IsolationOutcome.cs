using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>隔離実行一件の確定結果と実行の記録</summary>
/// <param name="Verdict">変異の確定結果</param>
/// <param name="ExecutedTests">実行を始めたテスト数</param>
/// <param name="ElapsedMs">起動から確定までの所要時間</param>
/// <param name="Detection">検出行列を求めた実行での検出行列の行</param>
/// <param name="DeadlineExpired">応答の期限が尽きて止めたか</param>
public sealed record IsolationOutcome(
    MutantVerdict Verdict,
    int ExecutedTests,
    double ElapsedMs,
    DetectionRow? Detection,
    bool DeadlineExpired = false
)
{
    /// <summary>要求された証跡を保存できなかったか</summary>
    internal bool EvidenceFailed { get; init; }
}

/// <summary>変異のない対照の実行の観測</summary>
/// <param name="CompletedMs">run の所要時間。要求した全テストが成功しなかったか、応答を得なかったときは不在</param>
/// <param name="ElapsedMs">起動から終わりまでの所要時間</param>
/// <param name="Failure">worker を開けなかったか、失敗を返したか、要求した全テストを成功させなかった理由。競合による遅れではなく runner の失敗なら存在</param>
public sealed record ControlRun(double? CompletedMs, double ElapsedMs, UnjudgedCause.RunnerFailure? Failure = null)
{
    /// <summary>要求された証跡を保存できなかったか</summary>
    internal bool EvidenceFailed { get; init; }
}
