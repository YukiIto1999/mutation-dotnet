using Mutation.Application;
using Mutation.Composition;

namespace Mutation.Cli.Commands;

public static partial class RunCommand
{
    /// <summary>
    /// 占有した出力先での走行
    /// 作業を残す指定も証拠の保存も checkpoint もなければ回収する作業領域を使用
    /// </summary>
    /// <param name="request">出力先を確定した走行の入力</param>
    /// <param name="breakAt">終了判定に使う score の下限</param>
    /// <param name="keepWork">完了した走行の作業も出力先に残す指定</param>
    /// <param name="checkpoint">再開できる走行を始めるか</param>
    /// <param name="resume">再開する走行の token(新しい走行なら不在)</param>
    /// <param name="termination">走行を止める信号</param>
    private static async Task<int> StartAsync(
        RunRequest request,
        double breakAt,
        bool keepWork,
        bool checkpoint,
        string? resume,
        TerminationSignals termination
    )
    {
        var owning = BuildCore.OwnOutput(request.OutputDirectory);
        if (owning.IsFailed(out var refused, out var ownership))
        {
            return await FailAsync(refused.Failure, termination).ConfigureAwait(false);
        }

        using (ownership)
        {
            var run =
                !keepWork && !request.RecordEvidence && !checkpoint && resume is null
                    ? RunWithTemporaryWorkAsync(request, breakAt, termination)
                    : ExecuteAsync(request, breakAt, checkpoint, resume, termination);
            return await run.ConfigureAwait(false);
        }
    }

    /// <summary>全件の判定を終えて報告を公開した場合だけ回収する作業領域での走行</summary>
    /// <param name="request">出力先を確定した走行の入力</param>
    /// <param name="breakAt">終了判定に使う score の下限</param>
    /// <param name="termination">走行を止める信号</param>
    /// <returns>報告を公開した走行の終了コード</returns>
    private static async Task<int> RunWithTemporaryWorkAsync(
        RunRequest request,
        double breakAt,
        TerminationSignals termination
    )
    {
        var path = Path.Combine(request.OutputDirectory, $"run-{Guid.NewGuid():N}");
        if (Path.Exists(path))
        {
            throw new IOException($"作業先が既に存在する: {path}");
        }

        var owned = Directory.CreateDirectory(path);
        var cleaned = false;
        try
        {
            var status = await ExecuteAsync(
                    request with
                    {
                        ScratchDirectory = owned.FullName,
                    },
                    breakAt,
                    false,
                    null,
                    termination
                )
                .ConfigureAwait(false);

            // 報告は公開し終えているので作業先を消せなくても走行の結果を維持
            cleaned =
                status is 0 or BelowBreakAt && TestLeftovers.TryDiscard(owned.FullName) is null;
            return status;
        }
        finally
        {
            if (!cleaned)
            {
                await Console
                    .Error.WriteLineAsync($"診断用の作業先: {owned.FullName}")
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>checkpoint を開いた走行の実行と要約の出力と終了コードの決定</summary>
    /// <param name="request">出力先を確定した走行の入力</param>
    /// <param name="breakAt">終了判定に使う score の下限</param>
    /// <param name="checkpoint">再開できる走行を始めるか</param>
    /// <param name="resume">再開する走行の token(新しい走行なら不在)</param>
    /// <param name="termination">走行を止める信号</param>
    private static async Task<int> ExecuteAsync(
        RunRequest request,
        double breakAt,
        bool checkpoint,
        string? resume,
        TerminationSignals termination
    )
    {
        if (checkpoint || resume is not null)
        {
            var opening = BuildCore.OpenCheckpoint(
                request,
                BitConverter.DoubleToInt64Bits(breakAt),
                resume
            );
            if (opening.IsFailed(out var unavailable, out var opened))
            {
                return await FailAsync(unavailable.Failure, termination).ConfigureAwait(false);
            }

            request = request with { Checkpoint = opened };
        }

        var outcome = await BuildCore
            .Create()
            .Run.ExecuteAsync(
                request,
                p => Console.Error.WriteLine(ProgressLines.Describe(p)),
                termination.Token
            )
            .ConfigureAwait(false);
        if (outcome.IsFailed(out var failed, out var result))
        {
            return await FailAsync(failed.Failure, termination).ConfigureAwait(false);
        }

        await Console.Out.WriteAsync(ConsoleSummary.Render(result)).ConfigureAwait(false);
        return await ExitCodeAsync(result, breakAt, termination.ExitCode).ConfigureAwait(false);
    }
}
