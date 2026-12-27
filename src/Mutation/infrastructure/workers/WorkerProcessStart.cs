using System.Collections.Concurrent;
using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>接続先を渡す host と、CLR の起動前に確定する配備先の選択</summary>
    private static Process Spawn(
        WorkerLaunchPlan launch,
        string? mount,
        string channel,
        IReadOnlyDictionary<string, string>? environment
    )
    {
        var start = StartInfo(launch, mount, channel, File.Exists);
        ChildEnvironment.Prepare(start);
        if (launch.Host.PipeEnvironment is { } pipe)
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
        return Process.Start(start)
            ?? throw new InvalidOperationException(
                $"worker process が起動しなかった: {start.FileName}"
            );
    }

    /// <summary>配備されている file と起動条件から決まる、worker の実行体と引数と標準入出力</summary>
    internal static ProcessStartInfo StartInfo(
        WorkerLaunchPlan launch,
        string? mount,
        string channel,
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
