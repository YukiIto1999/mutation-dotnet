using Mutation.Protocol;

namespace Mutation.ScriptedWorker;

/// <summary>証明付き共有実行の一件ずつの実行への台本の応答</summary>
internal sealed partial class ScriptedBehavior
{
    /// <summary>step のキーの接頭辞</summary>
    private const string StepKeyPrefix = "step";

    /// <summary>この process が step で活性化した変異の連番</summary>
    private readonly HashSet<int> stepped = [];

    /// <summary>台本に沿った一単位の実行の応答</summary>
    /// <param name="step">単位と変異と照合の指定</param>
    /// <returns>台本の応答。台本にない不活性の実行は状態を変えない成功</returns>
    private async Task<WorkerResponse> StepAsync(WorkerRequest.Step step)
    {
        await JournalAsync("step", step.Observe ? "observe" : "plain", $"{step.MutantId}", [.. step.TestIds], NoValue);
        var key = $"{StepKeyPrefix}:{step.MutantId}:{string.Join(",", step.TestIds)}";
        key = stepped.Select(earlier => $"{key}|after:{earlier}").FirstOrDefault(script.ContainsKey) ?? key;
        if (step.MutantId >= 0)
        {
            stepped.Add(step.MutantId);
        }

        await DelayAsync(key);
        if (script.TryGetValue(key, out var scripted))
        {
            return scripted;
        }

        return step.MutantId < 0
            ? new WorkerResponse.Stepped(WorkerContract.OutcomeSurvived, 1, false, [], [], [])
            : new WorkerResponse.Failed($"台本にない step: {key}");
    }
}
