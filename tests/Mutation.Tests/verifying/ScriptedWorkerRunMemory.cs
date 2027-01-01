using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>worker の常駐メモリを台本で決める実行</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>
    /// worker が最後に受けた指示から常駐メモリを決める台本
    /// 応えない指示を受けた worker の停止条件は期限ではなく常駐メモリの上限
    /// </summary>
    /// <param name="limitBytes">worker に課す常駐メモリの上限(課さなければ不在)</param>
    /// <param name="footprint">worker が最後に受けた指示からその worker の常駐メモリの最大への対応</param>
    /// <param name="silent">応えない指示の台本のキー</param>
    /// <param name="script">指示のキーに対する応答の台本</param>
    /// <returns>常駐メモリの台本を持つ検査環境</returns>
    public static ScriptedWorkerRun WithScriptedMemory(
        long? limitBytes,
        Func<WorkerCall, long> footprint,
        IReadOnlyCollection<string> silent,
        params (string Key, WorkerResponse Answer)[] script
    )
    {
        var run = new ScriptedWorkerRun(silent.ToDictionary(key => key, _ => NeverAnswers), script);
        var journal = Path.Combine(run.directory, JournalFileName);
        run.launch = run.launch with
        {
            MemoryLimitBytes = limitBytes,
            Footprint = processId =>
                File.Exists(journal)
                && File.ReadLines(journal)
                    .Select(WorkerCall.Parse)
                    .LastOrDefault(call => call.Pid == processId)
                    is { } last
                    ? footprint(last)
                    : null,
        };
        return run;
    }
}
