using System.Reflection;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;

namespace Mutation.Tests;

/// <summary>変異 assembly の切替クラス (worker と同じ環境変数の下で最初に使用)</summary>
internal static class StartupSwitch
{
    /// <summary>起動時の指示を環境変数に置いた状態での変異 assembly の最初の使用</summary>
    /// <param name="address">指示の宛先</param>
    /// <param name="instruction">切替クラスへの指示</param>
    /// <param name="use">切替クラスの初期化を起こす使用</param>
    internal static void Under(string address, string instruction, Action use)
    {
        var launch = new WorkerLaunchPlan(
            new WorkerHost("host", "worker.dll"),
            "tests.dll",
            "mutated",
            "Target",
            "results",
            address
        );
        var (name, value) = WorkerRequests.Environment(launch, instruction).Single();
        var outer = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            use();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, outer);
        }
    }

    /// <summary>引数のない切替クラスの操作</summary>
    /// <typeparam name="T">操作が返す観測の型</typeparam>
    /// <param name="assembly">変異 assembly</param>
    /// <param name="operation">操作の名前</param>
    /// <returns>切替クラスの観測</returns>
    internal static T Ask<T>(Assembly assembly, string operation) =>
        (T)
            assembly
                .GetType("MutationInjected.MutantSwitch")!
                .GetMethod(operation)!
                .Invoke(null, [])!;
}
