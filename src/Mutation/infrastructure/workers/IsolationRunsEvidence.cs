using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class IsolationRuns
{
    /// <summary>対照の実行の観測から、変異の判定と無関係な runner の失敗の取り出し。競合による遅れとは区別する</summary>
    private static UnjudgedCause.RunnerFailure? ControlFailure(
        Attempt? attempt,
        IReadOnlyList<string> requested
    ) =>
        attempt switch
        {
            null => null,
            { InitFailure: { } initFailure } => initFailure,
            { Exchange.Completed: { } completed } => RunEvidence.ControlFailure(
                completed,
                requested
            ),
            _ when VerdictInterpretation.Unobserved(attempt.Exchange, attempt.WorkerExited)
                    is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure } =>
                failure,
            _ => null,
        };

    /// <summary>新規 worker での一巡の観測</summary>
    /// <param name="Exchange">run の応答。worker を開けなかったときは init の応答</param>
    /// <param name="WorkerExited">応答を得た後に worker が終了していたか</param>
    /// <param name="TotalMs">起動から応答までの所要時間</param>
    /// <param name="RunMs">run 指示を送ってから応答までの所要時間</param>
    /// <param name="InitFailure">worker を開けなかったときの理由。開けたなら不在</param>
    /// <param name="PeakBytes">run を終えた worker の常駐メモリの最大。測れなければ不在</param>
    private sealed record Attempt(
        WorkerExchange Exchange,
        bool WorkerExited,
        double TotalMs,
        double RunMs,
        UnjudgedCause.RunnerFailure? InitFailure,
        long? PeakBytes = null
    );
}
