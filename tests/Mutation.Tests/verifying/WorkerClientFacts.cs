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

    /// <summary>自分で終わるのを待つ間に際限なく確保し始めた worker も、猶予を使い切る前に上限で止めること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_that_outgrows_its_memory_limit_while_it_exits_is_stopped()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const long limit = 100;
        using var fixture = new Fixture();
        // 読み手のいない FIFO への書き込みが、終わりかけの worker を引き留める
        using (var fifo = Process.Start("/bin/sh", ["-c", "mkfifo \"$0\"", fixture.ExitMarker]))
        {
            await fifo.WaitForExitAsync();
        }
        var timing = new ExitWatch();
        var client = await fixture.StartAsync(
            fixture.ExitMarker,
            configure: launch =>
                launch with
                {
                    Timing = timing,
                    MemoryLimitBytes = limit,
                    Footprint = _ => timing.Waits > 0 ? limit + 1 : 1,
                }
        );
        await Fixture.OpenAsync(client);

        client.Dispose();

        await Assert.That(timing.Waits).IsEqualTo(1);
    }

    /// <summary>応答を書き終えた後に常駐メモリの上限を超えて止めた worker の応答は、上限の超過に置き換えずに採ること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task An_answer_given_before_the_memory_limit_was_exceeded_is_kept()
    {
        const long limit = 100;
        using var fixture = new Fixture();
        var timing = new OutgrownAfterAnswer();
        using var client = await fixture.StartAsync(configure: launch =>
            launch with
            {
                Timing = timing,
                MemoryLimitBytes = limit,
                Footprint = _ => timing.Answered ? limit + 1 : 1,
            }
        );

        var exchange = await client.SendAsync(Fixture.Init, Patience.Limit);

        await Assert.That(client.HasExited).IsTrue();
        await Assert.That(exchange.Response).IsTypeOf<WorkerResponse.Opened>();
        await Assert.That(exchange.Overrun).IsNull();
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

    /// <summary>worker が自分で終わるのを待ち始めた回数を数える時計。猶予を使い切って殺した後にも待つので、そのときは 2 になる</summary>
    private sealed class ExitWatch : WorkerTiming
    {
        private int waits;

        /// <summary>終わるのを待ち始めた回数</summary>
        public int Waits => Volatile.Read(ref waits);

        /// <inheritdoc />
        public override TimeSpan ExitGrace
        {
            get
            {
                Interlocked.Increment(ref waits);
                return Patience.Limit;
            }
        }
    }

    /// <summary>応答を受けた後、上限の見張りが worker を止め終えるまで、応答を渡さない時計</summary>
    private sealed class OutgrownAfterAnswer : WorkerTiming
    {
        private volatile bool answered;

        /// <summary>worker の応答を受けたか</summary>
        public bool Answered => answered;

        /// <inheritdoc />
        public override async Task<string?> WaitAsync(
            Task<string?> response,
            int processId,
            int sequence,
            TimeSpan timeout,
            CancellationToken cancellation
        )
        {
            var line = await response.WaitAsync(timeout, cancellation);
            using var worker = Process.GetProcessById(processId);
            answered = true;
            await worker.WaitForExitAsync(cancellation).WaitAsync(timeout, cancellation);
            return line;
        }
    }

    /// <summary>台本と TMPDIR を置く検査ごとの directory</summary>
    private sealed class Fixture : IDisposable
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
