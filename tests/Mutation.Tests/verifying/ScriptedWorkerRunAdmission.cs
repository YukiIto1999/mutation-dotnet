using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>使えるメモリと lane の数を指定した台本の実行</summary>
internal sealed partial class ScriptedWorkerRun
{
    /// <summary>
    /// worker 一つ分の必要量
    /// 不在なら測れない機として起動を待たせない扱い
    /// </summary>
    public long? HostPeakBytes { get; set; }

    /// <summary>使えるメモリの量(worker がいくつ動いても一定)</summary>
    public long FreeBytes { get; set; }

    /// <summary>この台本のメモリによる入場の管理</summary>
    private MemoryAdmission Admission() => new(HostPeakBytes, () => FreeBytes);

    /// <summary>指定の数の lane での変異実行と worker の終了の観測</summary>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="lanes">同時に走らせる worker 数</param>
    /// <param name="plans">共有の計画を実行順に並べた変異計画</param>
    /// <returns>判定と操作の記録と終了後の process の状態</returns>
    public Task<ScriptedExecution> ExecuteLanesAsync(
        TestRoster roster,
        int lanes,
        params MutantPlan[] plans
    ) => RunAsync(roster, detectionMatrix: false, ExecutionControl.None, plans, lanes);
}
