using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>壊れていない再開記録でも、完了、引数、入力のどれかが合わなければ再開を断ることの検査</summary>
public sealed class RunCheckpointRefusalFacts : IDisposable
{
    /// <summary>この検査の走行の出力先</summary>
    private readonly string output = Directory
        .CreateTempSubdirectory("mutation-checkpoint")
        .FullName;

    /// <summary>中断せずに終わった走行は再開できないこと</summary>
    [Test]
    public async Task A_finished_run_never_resumes()
    {
        var finished = Opened(null);
        await Assert.That(finished.AcceptInputs(["sha-a"])).IsNull();
        await Assert.That(finished.Finish()).IsNull();

        await Assert.That(Reason(Open(finished.Token))).Contains("終了済み");
    }

    /// <summary>完了を書けなければ失敗を伝え、最後に確定した入力で再開できること</summary>
    [Test]
    public async Task A_failed_finish_keeps_the_last_durable_checkpoint_resumable()
    {
        var running = Opened(null);
        await Assert.That(running.AcceptInputs(["sha-a"])).IsNull();
        Directory.CreateDirectory(Path.Combine(running.WorkDirectory, "state.json.tmp"));

        var failure = running.Finish() as PipelineFailure.ContinuationUnavailable;

        await Assert.That(failure?.Reason).Contains("再開記録を確定");
        var resumed = Opened(running.Token);
        await Assert.That(resumed.AcceptInputs(["sha-a"])).IsNull();
        await Assert
            .That(
                (resumed.AcceptInputs(["sha-b"]) as PipelineFailure.ContinuationUnavailable)?.Reason
            )
            .Contains("入力の指紋");
    }

    /// <summary>走行の作業 directory を作れなければ、例外にせず、開けない理由を伝えること</summary>
    [Test]
    public async Task An_unusable_output_reports_why_the_run_cannot_begin()
    {
        await File.WriteAllTextAsync(Path.Combine(output, "work"), "");

        await Assert.That(Reason(Open(null))).Contains("再開記録を開けません");
    }

    /// <summary>判定か報告を変え得る引数が一つでも違えば再開できないこと</summary>
    /// <param name="changed">前の試行と変える引数</param>
    [Test]
    [Arguments("target")]
    [Arguments("selection")]
    [Arguments("execution")]
    [Arguments("baseline")]
    [Arguments("evidence")]
    [Arguments("threshold")]
    public async Task A_run_resumes_only_with_the_same_arguments(string changed)
    {
        var token = Interrupted(["sha-a"]);
        var request = Request();
        request = changed switch
        {
            "target" => request with
            {
                Targets = [request.Targets[0] with { Configuration = "Release" }],
            },
            "selection" => request with
            {
                Selection = request.Selection with { MutatePatterns = ["src/**"] },
            },
            "execution" => request with { Execution = request.Execution with { Concurrency = 2 } },
            "baseline" => request with { WithBaseline = true },
            "evidence" => request with { RecordEvidence = true },
            _ => request,
        };

        await Assert
            .That(Reason(Open(token, request, changed == "threshold" ? 1 : 0)))
            .Contains("実行の指定");
        var resumed = Opened(token);
        await Assert.That(resumed.IsResume).IsTrue();
        await Assert.That(resumed.Token).IsEqualTo(token);
    }

    /// <summary>再開した試行は、入力の指紋の内容、順、件数のどれが違っても受理しないこと</summary>
    /// <param name="inputs">再開した試行が読んだ入力の指紋。空白区切り</param>
    /// <param name="accepted">受理するべきか</param>
    [Test]
    [Arguments("sha-a sha-b", true)]
    [Arguments("sha-a sha-c", false)]
    [Arguments("sha-b sha-a", false)]
    [Arguments("sha-a", false)]
    [Arguments("SHA-A sha-b", false)]
    public async Task A_resumed_attempt_accepts_only_the_inputs_of_the_interrupted_one(
        string inputs,
        bool accepted
    )
    {
        var token = Interrupted(["sha-a", "sha-b"]);

        var resumed = Opened(token);

        await Assert.That(resumed.AcceptInputs(inputs.Split(' ')) is null).IsEqualTo(accepted);
    }

    /// <summary>試行ごとの判定の記録は、同じ作業 directory の下で前の試行と別の directory に置かれること</summary>
    [Test]
    public async Task Attempts_share_the_work_directory_and_never_the_records()
    {
        var first = Opened(null);
        await Assert.That(first.AcceptInputs(["sha-a"])).IsNull();

        var resumed = Opened(first.Token);

        await Assert.That(resumed.WorkDirectory).IsEqualTo(first.WorkDirectory);
        await Assert.That(resumed.AttemptDirectory).IsNotEqualTo(first.AttemptDirectory);
        await Assert
            .That(Path.GetDirectoryName(resumed.AttemptDirectory))
            .IsEqualTo(first.WorkDirectory);
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(output, recursive: true);

    /// <summary>入力を確認したまま終わらなかった走行の token</summary>
    /// <param name="inputs">確認した入力の指紋</param>
    /// <returns>再開に使う token</returns>
    private string Interrupted(IReadOnlyList<string> inputs)
    {
        var checkpoint = Opened(null);
        return checkpoint.AcceptInputs(inputs) is { } rejected
            ? throw new InvalidOperationException(rejected.ToString())
            : checkpoint.Token;
    }

    /// <summary>開けるはずの記録の準備</summary>
    /// <param name="token">再開する token。新しい走行なら不在</param>
    /// <returns>開いた記録</returns>
    private IRunCheckpoint Opened(string? token) =>
        Open(token).IsFailed(out var failure, out var checkpoint)
            ? throw new InvalidOperationException(failure.Failure.ToString())
            : checkpoint;

    /// <summary>記録を開けなかった理由の文言</summary>
    /// <param name="opened">開いた結果</param>
    /// <returns>理由。開けたか別の失敗なら不在</returns>
    private static string? Reason(Result<IRunCheckpoint, PipelineFailure> opened) =>
        opened.IsFailed(out var failure, out _)
            ? (failure.Failure as PipelineFailure.ContinuationUnavailable)?.Reason
            : null;

    /// <summary>同じ引数で記録を開く呼び出し</summary>
    /// <param name="token">再開する token。新しい走行なら不在</param>
    /// <param name="request">今回の引数。省けば同じ引数</param>
    /// <param name="threshold">終了の判定に使う閾値のビット列</param>
    /// <returns>開いた結果</returns>
    private Result<IRunCheckpoint, PipelineFailure> Open(
        string? token,
        RunRequest? request = null,
        long threshold = 0
    ) => RunCheckpoint.Open(request ?? Request(), threshold, token);

    /// <summary>再開の照合に使う引数</summary>
    /// <returns>前の試行と同じ引数</returns>
    private RunRequest Request() =>
        new(
            [new TargetProjects("/repo/Target.csproj", "/repo/Target.Tests.csproj", "Debug")],
            new MutationSelection([], null, false, [], []),
            new ExecutionSettings(1, false, false, false),
            output,
            false
        );
}
