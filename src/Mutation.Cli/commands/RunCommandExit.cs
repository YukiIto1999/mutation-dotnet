using Mutation.Domain;

namespace Mutation.Cli.Commands;

public static partial class RunCommand
{
    /// <summary>判定を確定できなかった変異が残って終わった走行の終了コード</summary>
    private const int UnjudgedRemain = 3;

    /// <summary>信号を受けずに取り消された走行の終了コード(SIGTERM の慣例に合わせた値)</summary>
    private const int InterruptedWithoutSignal = 143;

    /// <summary>全件の判定を終えて score が --break-at を下回った走行の終了コード</summary>
    private const int BelowBreakAt = 2;

    /// <summary>走行を終えさせた失敗の説明とその終了コード</summary>
    private static async Task<int> FailAsync(
        PipelineFailure failure,
        TerminationSignals termination
    )
    {
        await Console.Error.WriteLineAsync(FailureLines.Describe(failure)).ConfigureAwait(false);
        return failure is PipelineFailure.Interrupted
            ? termination.ExitCode ?? InterruptedWithoutSignal
            : 1;
    }

    /// <summary>取り消しと中断した対象と判定の残りと --break-at と score の突き合わせによる終了コードの決定</summary>
    private static async Task<int> ExitCodeAsync(
        MutationRunResult result,
        double breakAt,
        int? signalExit
    )
    {
        if (result.IsInterrupted)
        {
            await Console
                .Error.WriteLineAsync(
                    $"取り消しを受けて途中で止まった。判定を確定できなかった変異 {result.UnjudgedCount} 件は Pending として報告に残した"
                )
                .ConfigureAwait(false);
            return signalExit ?? InterruptedWithoutSignal;
        }

        if (result.Failures.Any())
        {
            await Console
                .Error.WriteLineAsync(
                    $"{result.Failures.Count()} 件の対象が中断した: {string.Join(", ", result.Failures.Select(f => f.Name))}"
                )
                .ConfigureAwait(false);
            return 1;
        }

        if (result.IncompleteSuites.Any() || result.IncompleteSuiteMatrices.Any())
        {
            var names = result
                .IncompleteSuites.Concat(result.IncompleteSuiteMatrices)
                .Select(suite => suite.Name);
            await Console
                .Error.WriteLineAsync(
                    $"全ての判定・行列がそろわなかった対象: {string.Join(", ", names)}"
                )
                .ConfigureAwait(false);
            return UnjudgedRemain;
        }

        if (result.UnjudgedCount > 0)
        {
            var runnerFailures =
                result.RunnerFailureCount > 0
                    ? $"。うち {result.RunnerFailureCount} 件は test runner の失敗で、検出には数えていない"
                    : "";
            await Console
                .Error.WriteLineAsync(
                    $"判定を確定できなかった変異 {result.UnjudgedCount} 件を Pending として報告に残した。全件の判定は確定していない{runnerFailures}"
                )
                .ConfigureAwait(false);
            return UnjudgedRemain;
        }

        if (breakAt < 0 || result.Score is not { } score || score * 100 >= breakAt)
        {
            return 0;
        }

        await Console
            .Error.WriteLineAsync(
                $"mutation score {score * 100:F2}% が --break-at {breakAt:F2} を下回った"
            )
            .ConfigureAwait(false);
        return BelowBreakAt;
    }
}
