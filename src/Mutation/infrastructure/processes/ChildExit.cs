using Mutation.Domain;

namespace Mutation.Infrastructure.Processes;

/// <summary>子 process 一つの終わり方と出力</summary>
/// <param name="ExitCode">終了コード(止めたか起動できなければ不在)</param>
/// <param name="Overrun">上限を超えて止めたときのその上限</param>
/// <param name="Cancelled">取り消しを受けて止めたか</param>
/// <param name="StartFailure">安全な起動か停止を確認できなかった理由</param>
/// <param name="OutputTail">標準出力と標準エラーの末尾</param>
/// <param name="ElapsedMs">所要時間</param>
/// <param name="Kept">求めた条件に合う出力の全ての行(求めていないか上限を超えれば不在)</param>
internal sealed record ChildExit(
    int? ExitCode,
    Overrun? Overrun,
    bool Cancelled,
    string? StartFailure,
    string OutputTail,
    double ElapsedMs,
    IReadOnlyList<string>? Kept = null
)
{
    /// <summary>子孫まで含めた常駐メモリの最大(測れなければ不在)</summary>
    public long? PeakBytes { get; init; }
}
