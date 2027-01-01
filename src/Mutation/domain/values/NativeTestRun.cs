using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>テスト基盤の記録によるテスト一件の結末</summary>
public enum NativeTestOutcome
{
    /// <summary>成功</summary>
    Passed,

    /// <summary>失敗</summary>
    Failed,

    /// <summary>未実行</summary>
    Skipped,

    /// <summary>成功でも失敗でも skip でもない結末(abort・timeout・error など)</summary>
    Abnormal,
}

/// <summary>テスト基盤が記録したテスト一件の結果</summary>
/// <param name="TestId">テスト基盤が記録した識別子</param>
/// <param name="Name">表示名</param>
/// <param name="Outcome">結末の分類</param>
/// <param name="RawOutcome">記録された結末の名前</param>
public sealed record NativeTestResult(
    string TestId,
    string Name,
    NativeTestOutcome Outcome,
    string RawOutcome
);

/// <summary>テスト process の終わり方</summary>
[Closed]
public abstract record NativeTestCompletion
{
    /// <summary>列挙した派生以外の終わり方を塞ぐ基底の構築</summary>
    private NativeTestCompletion() { }

    /// <summary>全テストの成功を示す終了コードで終わった結果</summary>
    public sealed record Passed : NativeTestCompletion;

    /// <summary>テストの失敗を示す終了コードで終わり記録も正常に完了した結果</summary>
    /// <param name="ExitCode">終了コード</param>
    public sealed record TestsFailed(int ExitCode) : NativeTestCompletion;

    /// <summary>失敗とも成功とも言えない終わり方(異常な終了コード・記録の欠落・中断の記録)</summary>
    /// <param name="Detail">終わり方の説明</param>
    public sealed record Abnormal(string Detail) : NativeTestCompletion;

    /// <summary>期限を超えて止めた結果</summary>
    /// <param name="Seconds">期限の秒数</param>
    public sealed record TimedOut(double Seconds) : NativeTestCompletion;

    /// <summary>process 木の常駐メモリの上限を超えて止めた結果</summary>
    /// <param name="LimitBytes">超えた上限</param>
    public sealed record MemoryExceeded(long LimitBytes) : NativeTestCompletion;

    /// <summary>取り消しを受けて止めた結果</summary>
    public sealed record Cancelled : NativeTestCompletion;
}

/// <summary>新規 process でのテストの実行一回の観測</summary>
/// <param name="Completion">process の終わり方</param>
/// <param name="Results">テスト基盤が記録したテストごとの結果(同じ識別子は一件へ畳んだ結果)</param>
/// <param name="ExitCode">終了コード(止めたか起動できなければ不在)</param>
/// <param name="Command">起動した実行 file と引数</param>
/// <param name="ReportPath">テスト基盤が書いた結果 file の path(なければ不在)</param>
/// <param name="OutputTail">標準出力と標準エラーの末尾</param>
/// <param name="ElapsedMs">所要時間</param>
public sealed record NativeTestRun(
    NativeTestCompletion Completion,
    IReadOnlyList<NativeTestResult> Results,
    int? ExitCode,
    IReadOnlyList<string> Command,
    string? ReportPath,
    string OutputTail,
    double ElapsedMs
)
{
    /// <summary>process が子 process まで含めて使った常駐メモリの最大値(測れなければ不在)</summary>
    public long? PeakBytes { get; init; }
}
