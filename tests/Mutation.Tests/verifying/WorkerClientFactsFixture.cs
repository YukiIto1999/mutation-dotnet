using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;

namespace Mutation.Tests;

public sealed partial class WorkerClientFacts
{
    /// <summary>台本と TMPDIR を置く検査ごとの directory</summary>
    internal sealed class Fixture : IDisposable
    {
        /// <summary>台本の worker の assembly 名</summary>
        private const string WorkerAssembly = "Mutation.ScriptedWorker.dll";

        /// <summary>Mutation.ScriptedWorker が正常に終わった印を書く path の環境変数</summary>
        private const string ExitMarkerVariable = "MUTATION_SCRIPTED_EXIT_MARKER";

        /// <summary>Mutation.ScriptedWorker が応える前に stdout と stderr へ書く文字数の環境変数</summary>
        private const string NoiseVariable = "MUTATION_SCRIPTED_NOISE";

        /// <summary>.NET の runtime が TMPDIR に作る file の名前の接頭辞</summary>
        private static readonly string[] RuntimePrefixes =
        [
            "dotnet-diagnostic-",
            "clr-debug-pipe-",
        ];

        /// <summary>この検査の台本と記録の専用 directory</summary>
        private readonly string directory = Path.Combine(
            Path.GetTempPath(),
            $"mutation-tests-{Guid.NewGuid():N}"
        );

        /// <summary>worker の TMPDIR</summary>
        private readonly string temporary;

        /// <summary>
        /// 台本の書き込み
        /// discover には応えず init には開設済みと答える台本
        /// </summary>
        public Fixture()
        {
            temporary = Path.Combine(directory, "tmp");
            Directory.CreateDirectory(temporary);
            File.WriteAllText(Path.Combine(directory, "script.json"), "{}");
            File.WriteAllText(Path.Combine(directory, "delays.json"), """{"discover":-1}""");
        }

        /// <summary>開設済みと答えさせる最初の要求</summary>
        public static WorkerRequest Init { get; } =
            new WorkerRequest.Init(
                "Scripted.Tests.dll",
                "mutated",
                "Scripted.Target",
                Instruction: null
            );

        /// <summary>worker が正常に終わったときだけ書かれる印の path</summary>
        public string ExitMarker => Path.Combine(directory, "exited");

        /// <summary>台本の worker の起動</summary>
        /// <param name="exitMarker">正常に終わった印を書かせる path(不在なら印の書き込みなし)</param>
        /// <param name="assembly">起動する worker の assembly 名</param>
        /// <param name="configure">検査に固有の起動条件(不在なら既定のまま起動)</param>
        /// <param name="noise">応える前に stdout と stderr へ書かせる文字数(不在なら書き込みなし)</param>
        /// <returns>起動済みの worker</returns>
        public async Task<WorkerClient> StartAsync(
            string? exitMarker = null,
            string assembly = WorkerAssembly,
            Func<WorkerLaunchPlan, WorkerLaunchPlan>? configure = null,
            int? noise = null
        )
        {
            var environment = new Dictionary<string, string> { ["TMPDIR"] = temporary };
            if (exitMarker is not null)
            {
                environment[ExitMarkerVariable] = exitMarker;
            }

            if (noise is { } characters)
            {
                environment[NoiseVariable] = $"{characters}";
            }

            var launch = new WorkerLaunchPlan(
                DefaultWorkerHost.Resolve() with
                {
                    DllPath = Path.Combine(AppContext.BaseDirectory, assembly),
                },
                Path.Combine(directory, "Scripted.Tests.dll"),
                directory,
                "Scripted.Target",
                directory,
                SwitchAddress: null
            )
            {
                Timing = new PatientExit(),
            };
            return await WorkerClient.StartAsync(configure?.Invoke(launch) ?? launch, environment);
        }

        /// <summary>init への応答を待って worker の runtime が起動し終えたことを確定</summary>
        /// <param name="client">起動済みの worker</param>
        /// <returns>応答を確かめるまでの非同期処理</returns>
        public static async Task OpenAsync(WorkerClient client)
        {
            var opened = await client.SendAsync(Init, Patience.Limit);
            await Assert.That(opened.Response).IsTypeOf<WorkerResponse.Opened>();
        }

        /// <summary>
        /// 正常に終わった印を読み手のいない FIFO にする設定
        /// 印を書く worker は終わりかけで停止
        /// </summary>
        /// <returns>FIFO を作り終えるまでの非同期処理</returns>
        public async Task HoldExitAsync()
        {
            using var fifo = Process.Start("/bin/sh", ["-c", "mkfifo \"$0\"", ExitMarker]);
            await fifo.WaitForExitAsync();
        }

        /// <summary>worker の代わりに接続も終了もせず止まったままの process を起動する条件</summary>
        /// <param name="launch">元の起動条件</param>
        /// <returns>起動する実行体だけを替えた条件</returns>
        public WorkerLaunchPlan NeverConnects(WorkerLaunchPlan launch)
        {
            var script = Path.Combine(directory, "never-connects.sh");
            File.WriteAllText(script, "kill -STOP $$\n");
            return launch with
            {
                Host = launch.Host with { ExecutablePath = "/bin/sh", DllPath = script },
            };
        }

        /// <summary>worker の TMPDIR に残った .NET の runtime の file の名前</summary>
        /// <returns>診断の socket と debugger の pipe の名前の列</returns>
        public List<string> RuntimeLeftovers() =>
            Directory
                .EnumerateFileSystemEntries(temporary)
                .Select(path => Path.GetFileName(path))
                .Where(name =>
                    RuntimePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
                )
                .ToList();

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(directory, recursive: true);
    }
}
