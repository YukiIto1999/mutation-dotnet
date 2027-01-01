using Mutation.Protocol;

namespace Mutation.ScriptedWorker;

/// <summary>証明付き共有実行の一件ずつの実行への台本の応答</summary>
internal sealed partial class ScriptedBehavior
{
    /// <summary>step のキーの接頭辞</summary>
    private const string StepKeyPrefix = "step";

    /// <summary>
    /// 名簿の順で行う直列の対照に答える台本のキー
    /// 所要時間の順を求めた要求ではその所要時間を後ろに添えたキー
    /// </summary>
    private const string SerialControlKey = "serial-control";

    /// <summary>先に走らせていない単位を後ろに続ける step のキーの印</summary>
    private const string SkippedMark = "|without:";

    /// <summary>この process が step で活性化した変異の連番</summary>
    private readonly HashSet<int> stepped = [];

    /// <summary>この process が不活性の step で走らせた単位</summary>
    private readonly HashSet<string> walked = new(StringComparer.Ordinal);

    /// <summary>台本に沿った一単位の実行の応答</summary>
    /// <param name="step">単位と変異と照合の指定</param>
    /// <returns>
    /// 台本の応答
    /// 台本にない不活性の実行は状態を変えない成功
    /// </returns>
    private async Task<WorkerResponse> StepAsync(WorkerRequest.Step step)
    {
        await JournalAsync(
            "step",
            step.Observe ? "observe" : "plain",
            $"{step.MutantId}",
            [.. step.TestIds],
            NoValue
        );
        var unit = string.Join(",", step.TestIds);
        var key = $"{StepKeyPrefix}:{step.MutantId}:{unit}";
        var skipping = $"{key}{SkippedMark}";
        key =
            stepped.Select(earlier => $"{key}|after:{earlier}").FirstOrDefault(script.ContainsKey)
            ?? script.Keys.FirstOrDefault(entry =>
                entry.StartsWith(skipping, StringComparison.Ordinal)
                && !walked.Contains(entry[skipping.Length..])
            )
            ?? key;
        if (step.MutantId >= 0)
        {
            stepped.Add(step.MutantId);
        }
        else
        {
            walked.Add(unit);
        }

        await DelayAsync(key);
        if (script.TryGetValue(key, out var scripted))
        {
            return scripted;
        }

        return step.MutantId < 0
            ? new WorkerResponse.Stepped(
                WorkerContract.OutcomeSurvived,
                1,
                false,
                [],
                [],
                [],
                step.TestIds.Count
            )
            : new WorkerResponse.Failed($"台本にない step: {key}");
    }

    /// <summary>台本に沿った直列の対照の応答</summary>
    /// <param name="serial">
    /// 走らせる名簿
    /// 所要時間の順の指定(指定がある場合のみ)
    /// </param>
    /// <returns>台本の応答(台本に無ければ失敗)</returns>
    private async Task<WorkerResponse> SerialControlAsync(WorkerRequest.SerialControl serial)
    {
        await JournalAsync(
            SerialControlKey,
            serial.CostsMs is null ? "roster" : "costed",
            NoValue,
            serial.TestIds,
            NoValue
        );
        var key = serial.CostsMs is { } costs
            ? $"{SerialControlKey}:{string.Join(',', costs)}"
            : SerialControlKey;
        return script.GetValueOrDefault(key)
            ?? new WorkerResponse.Failed($"台本にない直列の対照: {key}");
    }
}
