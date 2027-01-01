using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class IsolationRuns
{
    /// <summary>
    /// 対照の実行の観測から変異の判定と無関係な runner の失敗の取り出し
    /// 競合による遅れとの区別
    /// </summary>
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

    /// <summary>一巡の結果からの確定結果と実行の記録</summary>
    private IsolationOutcome Outcome(
        MutantPlan plan,
        Attempt attempt,
        IReadOnlyList<TestIndex> order,
        IReadOnlyList<string> requested
    )
    {
        if (attempt.InitFailure is { } initFailure)
        {
            return new IsolationOutcome(
                new MutantVerdict.Unjudged(initFailure),
                0,
                attempt.TotalMs,
                Row(order, null)
            );
        }

        var exchange = attempt.Exchange;
        var verdict = RunEvidence.Judge(
            exchange,
            attempt.WorkerExited,
            new RunExpectation(requested, detectionMatrix, plan.NoCoverageIfUnreached)
        );
        return new IsolationOutcome(
            verdict,
            Executed(exchange),
            attempt.TotalMs,
            exchange.Interrupted?.Row(order, roster)
                ?? Row(order, verdict is MutantVerdict.Unjudged ? null : exchange.Response),
            exchange.Overrun,
            Crashed(attempt)
        );
    }

    /// <summary>実行を始めたテスト数(最終応答が無ければ受理済みの途中結果の数)</summary>
    private static int Executed(WorkerExchange exchange) =>
        exchange.Response is WorkerResponse.RunCompleted completed
            ? completed.ExecutedTests ?? completed.CompletedTestIds?.Count ?? 0
            : exchange.Interrupted?.Count ?? 0;

    /// <summary>開いた worker が上限のうちに証跡の失敗なく run の応答を返さないまま終了したかの判定</summary>
    /// <remarks>取り消しで止めた worker もこの形になるので取り消しの有無は呼び出し側で確認</remarks>
    private static bool Crashed(Attempt attempt) =>
        attempt
            is {
                InitFailure: null,
                WorkerExited: true,
                Exchange: { Response: null, Overrun: null, EvidenceFailure: null }
            };

    /// <summary>新規 worker での一巡の観測</summary>
    /// <param name="Exchange">run の応答(worker を開けなかったときは init の応答)</param>
    /// <param name="WorkerExited">応答を得た後に worker が終了していたか</param>
    /// <param name="TotalMs">起動から応答までの所要時間</param>
    /// <param name="RunMs">run 指示を送ってから応答までの所要時間</param>
    /// <param name="InitFailure">worker を開けなかったときの理由(開けたなら不在)</param>
    /// <param name="PeakBytes">run を終えた worker の常駐メモリの最大(測れなければ不在)</param>
    private sealed record Attempt(
        WorkerExchange Exchange,
        bool WorkerExited,
        double TotalMs,
        double RunMs,
        UnjudgedCause.RunnerFailure? InitFailure,
        long? PeakBytes = null
    );
}
