using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>一指示に対する worker の応答と、その間の実 stdout の出力</summary>
/// <param name="Response">判定に使える応答</param>
/// <param name="Output">処理中に worker が実 stdout へ書いた行。直近数百行に切り詰める</param>
/// <param name="DeadlineExpired">応答の期限が尽きて worker を止めたか。取り消しで止めた場合は偽</param>
public sealed record WorkerExchange(WorkerResponse? Response, IReadOnlyList<string> Output, bool DeadlineExpired = false)
{
    /// <summary>テストの観測を伴って終わり、期限内に証跡まで保存できた run の応答。それ以外は不在</summary>
    internal WorkerResponse.RunCompleted? Completed =>
        this is { DeadlineExpired: false, EvidenceFailure: null, Response: WorkerResponse.RunCompleted completed } ? completed : null;

    /// <summary>要求された証跡を保存できなかった理由</summary>
    internal string? EvidenceFailure { get; init; }

    /// <summary>最終応答のない一実行で受理済みの途中結果</summary>
    internal MatrixReceipts? Interrupted { get; init; }
}
