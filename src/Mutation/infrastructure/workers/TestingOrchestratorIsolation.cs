using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>隔離 process での実行と、上限を超えた実行と応答せず終了した実行の確かめの記録</summary>
public sealed partial class TestingOrchestrator
{
    /// <summary>先に試したテストの列から、変異のない同じ列が新規 process で全て成功したかへの対応。同じ列を試す変異の間で一度だけ走らせる</summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> controls = new(
        StringComparer.Ordinal
    );

    /// <summary>隔離 process での一計画の実行と記録</summary>
    /// <remarks>
    /// 検出しそうなテストの指定があれば、別の新規 process でそれだけを先に走らせ、検出すれば確定する。検出しなければ、その実行からは何も採らずに全体を走らせる
    /// next があれば、その worker を最初の実行の間に起動しておく
    /// </remarks>
    private async Task RunIsolatedAsync(
        MutantPlan plan,
        MutantPlan? next,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        if (plan.Execution is not MutantExecution.Isolated { Likely: { } likely })
        {
            RecordIsolated(
                plan,
                await InspectAsync(plan, next, cancellation).ConfigureAwait(false),
                tally,
                cancellation
            );
            return;
        }

        var tried = await InspectAsync(plan with { Execution = likely }, next, cancellation)
            .ConfigureAwait(false);
        if (
            cancellation.IsCancellationRequested
            || await DetectedAsync(tried.Verdict, likely, cancellation).ConfigureAwait(false)
        )
        {
            RecordIsolated(plan, tried, tally, cancellation);
            return;
        }

        var whole = await InspectAsync(plan, null, cancellation).ConfigureAwait(false);
        whole = whole with
        {
            ExecutedTests = tried.ExecutedTests + whole.ExecutedTests,
            ElapsedMs = tried.ElapsedMs + whole.ElapsedMs,
        };
        RecordIsolated(plan, whole, tally, cancellation);
    }

    /// <summary>一部のテストだけの実行の結果を、変異の検出として採れるか</summary>
    /// <remarks>
    /// 選んだテストから始めて残りを続ける順も全テストの順の一つなので、その先頭での失敗は、変異がなければ同じ先頭が全て成功するときに検出である
    /// timeout の検出は、同じテストの変異のない実行を上限の確かめが済ませている
    /// </remarks>
    private async Task<bool> DetectedAsync(
        MutantVerdict verdict,
        MutantExecution.Isolated likely,
        CancellationToken cancellation
    ) =>
        verdict switch
        {
            MutantVerdict.TimedOut => true,
            MutantVerdict.Killed => await controls
                .GetOrAdd(
                    string.Join(',', likely.TestOrder.Select(test => test.Value)),
                    _ => new Lazy<Task<bool>>(async () =>
                        (
                            await isolationRuns
                                .ControlAsync(
                                    likely.TestOrder,
                                    TimeoutJudgement.ControlCeiling(likely.BudgetMs),
                                    cancellation
                                )
                                .ConfigureAwait(false)
                        ).CompletedMs
                            is not null
                    )
                )
                .Value.ConfigureAwait(false),
            _ => false,
        };

    /// <summary>一計画の隔離側のテスト列の、新規 process での検査。上限を超えたら変異による超過かを、応答せず終了したら変異による異常終了かを確かめる</summary>
    private async Task<IsolationOutcome> InspectAsync(
        MutantPlan plan,
        MutantPlan? next,
        CancellationToken cancellation
    )
    {
        var outcome = await isolationRuns.RunAsync(plan, cancellation, next).ConfigureAwait(false);
        return outcome.Overrun is null || cancellation.IsCancellationRequested
            ? await ConfirmCrashAsync(plan, outcome, cancellation).ConfigureAwait(false)
            : Following(
                outcome,
                await ConfirmOverrunAsync(plan, cancellation).ConfigureAwait(false)
            );
    }

    /// <summary>上限を超えた変異の確かめ。測り直した資源での再実行が応答せず終了したら、変異による異常終了かを続けて確かめる</summary>
    /// <remarks>深い再帰は stack を使い切る前に最初の期限に届くことがあり、測り直した期限の中で process が落ちる</remarks>
    private async Task<IsolationOutcome> ConfirmOverrunAsync(
        MutantPlan plan,
        CancellationToken cancellation
    ) =>
        await ConfirmCrashAsync(
                plan,
                await adjudication.AdjudicateAsync(plan, cancellation).ConfigureAwait(false),
                cancellation
            )
            .ConfigureAwait(false);

    /// <summary>応答せず終了した実行の、変異による異常終了かの確かめ。応答した実行と、取り消しで止めた実行はそのまま返す</summary>
    private async Task<IsolationOutcome> ConfirmCrashAsync(
        MutantPlan plan,
        IsolationOutcome outcome,
        CancellationToken cancellation
    ) =>
        outcome.WorkerCrashed && !cancellation.IsCancellationRequested
            ? Following(
                outcome,
                await crashes.AdjudicateAsync(plan, cancellation).ConfigureAwait(false)
            )
            : outcome;

    /// <summary>確かめの結果に、確かめる前の実行が途中まで返した検査の観測を残した結果</summary>
    private static IsolationOutcome Following(IsolationOutcome first, IsolationOutcome confirmed) =>
        first.Detection is { InterruptedRuns: { Count: > 0 } interrupted }
        && confirmed.Detection is { } last
            ? confirmed with
            {
                Detection = last with
                {
                    InterruptedRuns = [.. interrupted, .. last.InterruptedRuns],
                },
            }
            : confirmed;

    /// <summary>隔離側の結果の記録。取り消しを受けたら結果を採らない</summary>
    private static void RecordIsolated(
        MutantPlan plan,
        IsolationOutcome outcome,
        RunTally tally,
        CancellationToken cancellation
    )
    {
        if (cancellation.IsCancellationRequested)
        {
            tally.Abandon(plan, new UnjudgedCause.Interrupted());
            return;
        }

        tally.Record(
            plan,
            outcome.Verdict,
            outcome.ExecutedTests,
            outcome.ElapsedMs,
            isolated: true,
            outcome.Detection
        );
    }
}
