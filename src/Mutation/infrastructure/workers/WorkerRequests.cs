using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>起動計画から protocol 指示への写像</summary>
public static class WorkerRequests
{
    /// <summary>ホストを開く init 指示の組み立て</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="instruction">切替クラスへの指示(worker の起動時に環境変数で渡したもの)</param>
    /// <returns>起動直後の worker へ送る指示</returns>
    public static WorkerRequest.Init Init(
        WorkerLaunchPlan launch,
        string instruction = InjectionContract.NoInstruction
    ) =>
        new(
            launch.TestAssemblyPath,
            launch.MutatedDirectory,
            launch.TargetAssemblyName,
            launch.Original ? null : instruction
        )
        {
            TestingPlatformApplication =
                launch.TestRunner == NativeRunner.TestingPlatformApplication,
            ExcludedTraits =
            [
                .. launch.ExcludedTraits.Conditions.Select(condition => new ExcludedTrait(
                    condition.Key,
                    condition.Value
                )),
            ],
        };

    /// <summary>起動時の指示に変異 assembly の宛先を付けて切替クラスへ渡す環境変数の組み立て</summary>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="instruction">切替クラスへの指示</param>
    /// <returns>worker の process に足す環境変数(切替クラスのない元の成果物なら空)</returns>
    public static IReadOnlyDictionary<string, string> Environment(
        WorkerLaunchPlan launch,
        string instruction
    ) =>
        launch.SwitchAddress is { } address
            ? new Dictionary<string, string>
            {
                [InjectionContract.SwitchEnvironmentVariable] =
                    instruction + InjectionContract.Addressee + address,
            }
            : new Dictionary<string, string>();
}
