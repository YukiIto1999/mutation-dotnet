using Mutation.Protocol;

namespace Mutation.ScriptedWorker;

/// <summary>run のキーの解決と、検出かつ未到達の応答で汚れる共有 worker の再現</summary>
internal sealed partial class ScriptedBehavior
{
    /// <summary>stack overflow で落ちた .NET の process と同じ終了コード</summary>
    private const int CrashExitCode = 134;

    /// <summary>汚れた process が返す検出のテスト名</summary>
    private const string PollutedKillerTest = "(polluted shared worker)";

    /// <summary>検出かつ未到達の応答を返して汚れたか</summary>
    private bool polluted;

    /// <summary>台本と process の汚染状態に応じた変異実行の応答</summary>
    /// <param name="run">活性化する変異とテスト列の指示</param>
    /// <returns>変異の検査結果または台本不足の失敗</returns>
    private async Task<WorkerResponse> RunAsync(WorkerRequest.Run run)
    {
        var mode = run.HitLimit is null ? "isolated" : "shared";
        await JournalAsync("run", mode, $"{run.MutantId}", run.TestIds, Stop(run));
        if (MatrixRefusal(run) is { } refusal)
        {
            return refusal;
        }
        if (polluted)
        {
            return new WorkerResponse.RunCompleted(
                WorkerContract.OutcomeKilled,
                PollutedKillerTest,
                null,
                0,
                true
            );
        }

        var key = $"{mode}:{run.MutantId}";
        var narrowed = $"{key}:{string.Join(',', run.TestIds)}";
        key = script.ContainsKey(narrowed) || delaysMs.ContainsKey(narrowed) ? narrowed : key;
        var crashing =
            crashes.TryGetValue(key, out var triggers) && triggers.All(run.TestIds.Contains);
        if (!StageProgress(key, run, crashing) && crashing)
        {
            Environment.Exit(CrashExitCode);
        }

        await DelayAsync(key);
        var answer = script.TryGetValue(key, out var scripted)
            ? scripted
            : new WorkerResponse.Failed($"台本にない run: {key}");
        polluted =
            answer
                is WorkerResponse.RunCompleted
                {
                    Outcome: WorkerContract.OutcomeKilled,
                    Reached: false
                };
        return WithRunId(Expanded(answer, run), run);
    }

    /// <summary>run の打ち切り方の目印</summary>
    private static string Stop(WorkerRequest.Run run) =>
        run switch
        {
            { AllFailures: true } => "all",
            { Partial: true } => "partial",
            _ => "first",
        };

    /// <summary>短縮台本の「全件成功」「この一件が失敗」を wire 上の UID 記録へ展開した応答</summary>
    /// <remarks>明示的に指定された不完全・矛盾した配列は変更しない</remarks>
    private static WorkerResponse Expanded(WorkerResponse answer, WorkerRequest.Run run) =>
        answer switch
        {
            WorkerResponse.RunCompleted
            {
                FailedTestIds: null,
                CompletedTestIds: null,
                Outcome: WorkerContract.OutcomeSurvived
            } passed => passed with
            {
                FailedTestIds = [],
                CompletedTestIds = run.TestIds,
            },
            WorkerResponse.RunCompleted
            {
                FailedTestIds: null,
                CompletedTestIds: null,
                Outcome: WorkerContract.OutcomeKilled,
                KillerTest: { } failed
            } killed => killed with
            {
                FailedTestIds = [failed],
                CompletedTestIds = run.AllFailures ? run.TestIds : [failed],
            },
            _ => answer,
        };
}
