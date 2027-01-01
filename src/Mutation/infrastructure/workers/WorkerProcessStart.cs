using System.Collections.Concurrent;
using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>worker process の起動</summary>
    private static Process Spawn(ProcessStartInfo start) =>
        Process.Start(start)
        ?? throw new InvalidOperationException(
            $"worker process が起動しなかった: {start.FileName}"
        );

    /// <summary>配備されている file と起動条件から決まる worker の実行体と引数と標準入出力と環境</summary>
    /// <param name="launch">worker の配置とテスト</param>
    /// <param name="mount">配備先に対象を重ねる bwrap の絶対 path(重ねなければ不在)</param>
    /// <param name="channel">worker が接続する先</param>
    /// <param name="environment">この worker だけに渡す環境変数(無ければ不在)</param>
    /// <param name="exists">file があるか</param>
    internal static ProcessStartInfo StartInfo(
        WorkerLaunchPlan launch,
        string? mount,
        string channel,
        IReadOnlyDictionary<string, string>? environment,
        Func<string, bool> exists
    )
    {
        var host = launch.Host;
        var start = new ProcessStartInfo(host.ExecutablePath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        SetEnvironment(start, host, environment);
        var platform = launch.TestRunner == NativeRunner.TestingPlatformApplication;
        if (mount is not null)
        {
            ConfigureMount(start, launch, mount, exists);
        }
        var runtimeConfig = Path.ChangeExtension(launch.TestAssemblyPath, ".runtimeconfig.json");
        if (platform || exists(runtimeConfig))
        {
            Add(start, "exec", "--runtimeconfig", runtimeConfig);
            if (mount is not null)
            {
                Add(
                    start,
                    "--depsfile",
                    Path.ChangeExtension(launch.TestAssemblyPath, ".deps.json")
                );
            }
        }
        start.ArgumentList.Add(host.DllPath);
        if (mount is not null)
        {
            start.ArgumentList.Add("--test-deployment");
        }
        Add(start, "--channel", channel, "--results-directory", launch.ResultsDirectory);
        return start;
    }

    /// <summary>受け継ぐ環境の調整とこの worker だけの環境変数の追加</summary>
    private static void SetEnvironment(
        ProcessStartInfo start,
        WorkerHost host,
        IReadOnlyDictionary<string, string>? environment
    )
    {
        ChildEnvironment.Prepare(start);
        if (host.PipeEnvironment is { } pipe)
        {
            start.Environment[pipe.Key] = pipe.Value;
        }

        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                start.Environment[key] = value;
            }
        }
    }

    private static void ConfigureMount(
        ProcessStartInfo start,
        WorkerLaunchPlan launch,
        string mount,
        Func<string, bool> exists
    )
    {
        if (!Path.IsPathFullyQualified(mount))
        {
            throw new ArgumentException("MUTATION_MTP_BWRAP には bwrap の絶対 path が必要");
        }
        start.FileName = mount;
        Add(start, "--die-with-parent", "--bind", "/", "/", "--dev-bind", "/dev", "/dev");
        var deployed = Path.GetDirectoryName(launch.TestAssemblyPath)!;
        var name = launch.TargetAssemblyName;
        Bind(start, launch.MutatedDirectory, deployed, name + ".dll");
        if (
            exists(Path.Combine(launch.MutatedDirectory, name + ".pdb"))
            && exists(Path.Combine(deployed, name + ".pdb"))
        )
        {
            Bind(start, launch.MutatedDirectory, deployed, name + ".pdb");
        }
        Add(start, "--", launch.Host.ExecutablePath);
    }

    /// <summary>Linux の parent-death signal を一時的な呼出し thread でなく CLI の寿命に結び付ける起動元</summary>
    private static class MountParent
    {
        private static readonly BlockingCollection<(
            WorkerLaunchPlan Plan,
            string Mount,
            IReadOnlyDictionary<string, string>? Environment,
            TaskCompletionSource<WorkerClient> Reply
        )> Requests = new();

        static MountParent() =>
            new Thread(Serve) { IsBackground = true, Name = "MTP mount parent" }.Start();

        internal static Task<WorkerClient> Enqueue(
            WorkerLaunchPlan launch,
            string mount,
            IReadOnlyDictionary<string, string>? environment
        )
        {
            var reply = new TaskCompletionSource<WorkerClient>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            Requests.Add((launch, mount, environment, reply));
            return reply.Task;
        }

        private static void Serve()
        {
            foreach (var (plan, mount, environment, reply) in Requests.GetConsumingEnumerable())
            {
                try
                {
                    reply.SetResult(WorkerClient.Open(plan, mount, environment));
                }
                catch (Exception error)
                {
                    reply.SetException(error);
                }
            }
        }
    }

    private static void Bind(
        ProcessStartInfo start,
        string source,
        string deployment,
        string name
    ) => Add(start, "--ro-bind", Path.Combine(source, name), Path.Combine(deployment, name));

    private static void Add(ProcessStartInfo start, params ReadOnlySpan<string> arguments)
    {
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
    }
}
