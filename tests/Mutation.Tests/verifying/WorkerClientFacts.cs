using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker の止め方が、一時 directory とテストのコードの後始末に残すものの検査</summary>
/// <remarks>台本の worker を本物の WorkerClient で起動し、TMPDIR を検査ごとの directory へ向ける</remarks>
public sealed class WorkerClientFacts
{
    /// <summary>期限で殺されても、.NET の runtime が一時 directory に診断の socket と debugger の pipe を残さないこと</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_killed_at_its_deadline_leaves_no_runtime_files_in_the_temporary_directory()
    {
        using var fixture = new Fixture();
        using var client = await fixture.StartAsync();
        await Fixture.OpenAsync(client);

        var exchange = await client.SendAsync(
            new WorkerRequest.Discover(),
            TimeSpan.FromMilliseconds(200)
        );

        await Assert.That(exchange.Overrun).IsEqualTo(new Overrun.Deadline());
        await Assert.That(fixture.RuntimeLeftovers()).IsEmpty();
    }

    /// <summary>応答を終えた worker は破棄で自分で終わり、テストのコードが ProcessExit に置いた後始末が走ること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_disposed_after_answering_ends_by_itself_and_runs_its_exit_time_cleanup()
    {
        using var fixture = new Fixture();
        var client = await fixture.StartAsync(fixture.ExitMarker);
        await Fixture.OpenAsync(client);

        client.Dispose();

        await Assert.That(File.Exists(fixture.ExitMarker)).IsTrue();

        // 片付けの途中の失敗を伝える呼び手は、同じ worker をもう一度解放することがある
        client.Dispose();
    }

    /// <summary>自分で終わり始めたまま猶予を過ぎても終わらない worker は、破棄が殺して残さないこと</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_stuck_in_its_exit_time_cleanup_is_killed_after_the_grace()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new Fixture();
        await fixture.HoldExitAsync();
        var timing = new HurriedExit();
        var client = await fixture.StartAsync(
            fixture.ExitMarker,
            configure: launch => launch with { Timing = timing }
        );
        await Fixture.OpenAsync(client);
        using var worker = Process.GetProcessById(timing.ProcessId);

        client.Dispose();

        var ended = worker.HasExited;
        if (!ended)
        {
            worker.Kill();
        }

        await Assert.That(ended).IsTrue();

        // 殺すには process の一覧を数えるので時間がかかり、猶予を与えずに殺しても、後始末の短い worker は先に終わる。猶予は回数で確かめる
        await Assert.That(timing.Waits).IsEqualTo(2);
    }

    /// <summary>テストが stdout と stderr へ pipe に入り切らない量を書いても、読み捨てて応答まで進むこと</summary>
    /// <returns>交換の結果まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_writing_more_than_a_pipe_holds_still_answers()
    {
        using var fixture = new Fixture();
        using var client = await fixture.StartAsync(noise: 1 << 20);

        await Fixture.OpenAsync(client);
    }

    /// <summary>接続する前に終わった worker は、期限を待たずに応答なしの終了として届くこと</summary>
    /// <returns>交換の結果まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_that_ends_before_connecting_ends_the_exchange_at_once()
    {
        using var fixture = new Fixture();
        using var client = await fixture.StartAsync(assembly: "Missing.Worker.dll");

        var exchange = await client.SendAsync(Fixture.Init, Patience.Limit);

        await Assert.That(exchange.Response).IsNull();
        await Assert.That(exchange.Overrun).IsNull();
        await Assert.That(client.HasExited).IsTrue();
    }

    /// <summary>接続していない worker にも最初の要求の期限が効き、期限で止まること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task The_deadline_of_the_first_request_covers_the_start_of_the_worker()
    {
        using var fixture = new Fixture();
        var client = await fixture.StartAsync(fixture.ExitMarker);

        var exchange = await client.SendAsync(Fixture.Init, TimeSpan.Zero);
        client.Dispose();

        await Assert.That(exchange.Overrun).IsEqualTo(new Overrun.Deadline());
        await Assert.That(File.Exists(fixture.ExitMarker)).IsFalse();
    }

    /// <summary>混んだ機でも、worker を殺さずに自分で終わるまで待つ時計</summary>
    private sealed class PatientExit : WorkerTiming
    {
        /// <inheritdoc />
        public override TimeSpan ExitGrace => Patience.Limit;
    }

    /// <summary>worker が自分で終わるのはほとんど待たず、殺した worker の終わりは十分に待つ時計</summary>
    private sealed class HurriedExit : WorkerTiming
    {
        /// <summary>worker の終わりを待った回数。猶予を与えてから殺すと、殺した後の待ちと合わせて 2 になる</summary>
        public int Waits { get; private set; }

        /// <summary>応答を待った worker の process 番号</summary>
        public int ProcessId { get; private set; }

        /// <inheritdoc />
        public override TimeSpan ExitGrace =>
            ++Waits == 1 ? TimeSpan.FromMilliseconds(50) : Patience.Limit;

        /// <inheritdoc />
        public override Task<string?> WaitAsync(
            Task<string?> response,
            int processId,
            int sequence,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            ProcessId = processId;
            return base.WaitAsync(response, processId, sequence, timeout, cancellation);
        }
    }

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

        /// <summary>台本の書き込み。discover には応えず、init には開設済みと答える</summary>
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
        /// <param name="exitMarker">正常に終わった印を書かせる path。不在なら書かせない</param>
        /// <param name="assembly">起動する worker の assembly 名</param>
        /// <param name="configure">検査に固有の起動条件。不在なら既定のまま起動する</param>
        /// <param name="noise">応える前に stdout と stderr へ書かせる文字数。不在なら書かせない</param>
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

        /// <summary>init への応答を待つことで、worker の runtime が起動し終えたことの確定</summary>
        /// <param name="client">起動済みの worker</param>
        /// <returns>応答を確かめるまでの非同期処理</returns>
        public static async Task OpenAsync(WorkerClient client)
        {
            var opened = await client.SendAsync(Init, Patience.Limit);
            await Assert.That(opened.Response).IsTypeOf<WorkerResponse.Opened>();
        }

        /// <summary>正常に終わった印を、読み手のいない FIFO にする。印を書く worker は終わりかけで止まる</summary>
        /// <returns>FIFO を作り終えるまでの非同期処理</returns>
        public async Task HoldExitAsync()
        {
            using var fifo = Process.Start("/bin/sh", ["-c", "mkfifo \"$0\"", ExitMarker]);
            await fifo.WaitForExitAsync();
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
