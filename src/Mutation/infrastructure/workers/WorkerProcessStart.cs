using System.Diagnostics;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>基準と変異で同じテスト実行体の設定を使う worker の起動</summary>
internal static class WorkerProcessStart
{
    /// <summary>プロトコルの pipe を引き継ぐ host と、CLR の起動前に確定する配備先の選択</summary>
    internal static ProcessStartInfo Create(WorkerLaunchPlan launch, string requestHandle, string responseHandle,
        IReadOnlyDictionary<string, string>? environment)
    {
        var host = launch.Host;
        var start = new ProcessStartInfo(host.ExecutablePath)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var platform = launch.TestRunner == NativeRunner.TestingPlatformApplication;
        var mount = platform && launch.Strict ? host.TestDeploymentMount : null;
        if (mount is not null)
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
            if (File.Exists(Path.Combine(launch.MutatedDirectory, name + ".pdb")) && File.Exists(Path.Combine(deployed, name + ".pdb")))
            {
                Bind(start, launch.MutatedDirectory, deployed, name + ".pdb");
            }
            Add(start, "--", host.ExecutablePath);
        }
        if (platform)
        {
            Add(start, "exec", "--runtimeconfig", Path.ChangeExtension(launch.TestAssemblyPath, ".runtimeconfig.json"));
            if (mount is not null)
            {
                Add(start, "--depsfile", Path.ChangeExtension(launch.TestAssemblyPath, ".deps.json"));
            }
        }
        start.ArgumentList.Add(host.DllPath);
        if (mount is not null)
        {
            start.ArgumentList.Add("--test-deployment");
        }
        Add(start, "--request-handle", requestHandle, "--response-handle", responseHandle, "--results-directory", launch.ResultsDirectory);
        if (!platform)
        {
            start.Environment["DOTNET_TieredPGO"] = "0";
        }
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
        return start;
    }

    private static void Bind(ProcessStartInfo start, string source, string deployment, string name) =>
        Add(start, "--ro-bind", Path.Combine(source, name), Path.Combine(deployment, name));

    private static void Add(ProcessStartInfo start, params ReadOnlySpan<string> arguments)
    {
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
    }
}
