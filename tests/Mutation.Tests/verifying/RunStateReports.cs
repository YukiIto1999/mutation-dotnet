using System.Text.Json;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>走行の状態の検査が書き出して読み戻す、二つの報告とその run の記録の照合</summary>
internal static class RunStateReports
{
    /// <summary>run の記録が、状態と未判定の内訳を持つこと</summary>
    public static async Task AssertRunAsync(
        JsonElement run,
        string state,
        int unjudged,
        int notRun,
        int interrupted,
        int contended,
        int runnerFailure = 0
    )
    {
        await Assert.That(run.GetProperty("state").GetString()).IsEqualTo(state);
        await Assert.That(run.GetProperty("unjudged").GetInt32()).IsEqualTo(unjudged);
        var by = run.GetProperty("unjudgedBy");
        await Assert.That(by.GetProperty("notRun").GetInt32()).IsEqualTo(notRun);
        await Assert.That(by.GetProperty("interrupted").GetInt32()).IsEqualTo(interrupted);
        await Assert.That(by.GetProperty("contendedTimeout").GetInt32()).IsEqualTo(contended);
        await Assert.That(by.GetProperty("runnerFailure").GetInt32()).IsEqualTo(runnerFailure);
    }

    /// <summary>判定を連番順に持つ一対象の走行結果</summary>
    public static MutationRunResult Result(MutantVerdict[] verdicts) =>
        WrittenReports.Run(Target(verdicts));

    /// <summary>連番順の判定を持つ対象一件の確定結果</summary>
    public static TargetResult Target(MutantVerdict[] verdicts) =>
        WrittenReports.Target("T", verdicts);

    /// <summary>二つの報告の書き出しと読み戻し</summary>
    public static (JsonElement Report, JsonElement Timings) Written(MutationRunResult result)
    {
        var reports = WrittenReports.Of(result);
        return (reports["mutation-report.json"], reports["timings.json"]);
    }
}
