using Mutation.Composition;

namespace Mutation.Cli.Commands;

/// <summary>変更ごとの検査として変わった行に重なる未検出の変異を判定する command</summary>
public static class ChangedLinesCommand
{
    /// <summary>変わった行に重なる変異を `run --since` の報告から取り出す処理と未検出の有無の判定</summary>
    /// <param name="report">-r, `run` が書き出した mutation-report.json の path</param>
    /// <param name="since">
    /// 差分の基点になる git の参照
    /// `run` の `--since` に渡したものと同じ値
    /// </param>
    /// <returns>
    /// 未検出が無ければ 0
    /// 報告か差分を得られない場合か未検出が無く判定を確定できなかった変異が変わった行にある場合か止まった走行の報告で合否の根拠にならない場合は 1
    /// 未検出があれば 2
    /// </returns>
    public static async Task<int> Run(string report, string since)
    {
        var outcome = BuildCore.Create().ChangedLines.Execute(Path.GetFullPath(report), since);
        if (outcome.IsFailed(out var failed, out var verdicts))
        {
            await Console
                .Error.WriteLineAsync(FailureLines.Describe(failed.Failure))
                .ConfigureAwait(false);
            return 1;
        }

        await Console
            .Out.WriteAsync(ChangedLineSummary.Render(verdicts, Environment.CurrentDirectory))
            .ConfigureAwait(false);
        return verdicts.Undetected.Count == 0 ? 0 : 2;
    }
}
