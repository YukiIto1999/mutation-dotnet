namespace Mutation.Protocol;

/// <summary>CLI と worker の間の一行 JSON の取り決め</summary>
public static class WorkerContract
{
    /// <summary>run の結末で検出を表す値</summary>
    public const string OutcomeKilled = "killed";

    /// <summary>run の結末で生存を表す値</summary>
    public const string OutcomeSurvived = "survived";

    /// <summary>run の結末で probe 上限超過を表す値</summary>
    public const string OutcomeHitLimit = "hitlimit";

    /// <summary>baseline のテスト結果で成功を表す値</summary>
    public const string StatusPassed = "passed";

    /// <summary>baseline のテスト結果で失敗(assertion の失敗、例外、テスト単位の時間切れ)を表す値</summary>
    public const string StatusFailed = "failed";

    /// <summary>baseline のテスト結果で skip や判定不能の結果(inconclusive など)を表す値</summary>
    public const string StatusSkipped = "skipped";

    /// <summary>baseline のテスト結果で、要求したのに成功・失敗・skip のどの結果も観測しなかったことを表す値</summary>
    public const string StatusNotRun = "notrun";

    /// <summary>worker が一指示の処理を終えたことを実 stdout に刻む目印</summary>
    public const string OutputSentinel = "@@mutation-request-done";
}
