using System.Collections.Concurrent;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>一回の実行呼び出しに閉じた判定の集計</summary>
/// <param name="total">実行する変異計画の件数</param>
/// <param name="progress">進行を伝える通知先</param>
/// <param name="settled">判定が確定するか取り下げられるたびに呼ぶ通知先</param>
public sealed class RunTally(
    int total,
    Action<RunProgress> progress,
    Action<MutantId, MutantVerdict> settled
)
{
    /// <summary>確定した判定の集まり</summary>
    private readonly ConcurrentDictionary<MutantId, MutantVerdict> verdicts = [];

    /// <summary>変異ごとの検出行列の行の集まり</summary>
    private readonly ConcurrentDictionary<MutantId, DetectionRow> detections = [];

    /// <summary>変異ごとの実行の記録</summary>
    private readonly ConcurrentDictionary<MutantId, MutantTiming> timings = [];

    /// <summary>判定に至らず別の実行に引き継いだ変異にそれまでに費やした時間とテストの数</summary>
    private readonly ConcurrentDictionary<
        MutantId,
        (double ElapsedMs, int ExecutedTests)
    > carried = [];

    /// <summary>確定した件数を伝える間引き</summary>
    private readonly ProgressCadence cadence = new(total, TimeProvider.System);

    /// <summary>確定した件数</summary>
    private int completed;

    /// <summary>worker を作り直した回数</summary>
    private int restarts;

    /// <summary>一変異の判定と実行の記録</summary>
    /// <param name="plan">実行した変異計画</param>
    /// <param name="verdict">確定した結果</param>
    /// <param name="executedTests">実行を始めたテスト数</param>
    /// <param name="elapsedMs">実行の所要時間</param>
    /// <param name="isolated">隔離 process での実行だったか</param>
    /// <param name="detection">検出行列を求めた実行での検出行列の行</param>
    public void Record(
        MutantPlan plan,
        MutantVerdict verdict,
        int executedTests,
        double elapsedMs,
        bool isolated,
        DetectionRow? detection
    )
    {
        verdicts[plan.MutantId] = verdict;
        if (detection is not null)
        {
            detections[plan.MutantId] = detection;
        }

        carried.TryRemove(plan.MutantId, out var before);
        timings[plan.MutantId] = new MutantTiming(
            plan.MutantId,
            before.ElapsedMs + elapsedMs,
            before.ExecutedTests + executedTests,
            isolated
        );
        if (verdict is not MutantVerdict.Unjudged)
        {
            settled(plan.MutantId, verdict);
        }

        var done = Interlocked.Increment(ref completed);
        if (cadence.Due(done))
        {
            progress(new RunProgress.VerdictProgress(done, total));
        }
    }

    /// <summary>
    /// 変異を別の実行に引き継ぐ処理
    /// 確定した判定があれば取り下げてもう一度検査するまで未判定に戻す処理
    /// </summary>
    /// <param name="plan">引き継ぐ変異計画</param>
    /// <param name="elapsedMs">ここまでにこの変異に費やした時間(次の記録に加算)</param>
    /// <param name="executedTests">ここまでにこの変異で実行を始めたテスト数(次の記録に加算)</param>
    public void Withdraw(MutantPlan plan, double elapsedMs, int executedTests)
    {
        carried[plan.MutantId] = (elapsedMs, executedTests);
        if (!verdicts.TryRemove(plan.MutantId, out _))
        {
            return;
        }

        timings.TryRemove(plan.MutantId, out _);
        settled(plan.MutantId, new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()));
        Interlocked.Decrement(ref completed);
    }

    /// <summary>
    /// 判定を確定できなかった変異の記録
    /// 確定した件数にも確定の通知にも数えない記録
    /// </summary>
    /// <param name="plan">判定を確定できなかった変異計画</param>
    /// <param name="cause">確定できなかった理由</param>
    public void Abandon(MutantPlan plan, UnjudgedCause cause) =>
        verdicts[plan.MutantId] = new MutantVerdict.Unjudged(cause);

    /// <summary>取りかからなかった計画を実行に至らなかった未判定として残す記録</summary>
    /// <param name="plans">取りかからなかった変異計画</param>
    public void AbandonAll(IEnumerable<MutantPlan> plans)
    {
        foreach (var plan in plans)
        {
            Abandon(plan, new UnjudgedCause.NotRun());
        }
    }

    /// <summary>worker を作り直した回数の加算</summary>
    public void CountRestart() => Interlocked.Increment(ref restarts);

    /// <summary>ここまでの記録の集計</summary>
    /// <returns>この呼び出し分の判定と記録</returns>
    public OrchestrationResult Result() => new(verdicts, [.. timings.Values], restarts, detections);
}
