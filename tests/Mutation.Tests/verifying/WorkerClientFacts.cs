using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker の止め方が一時 directory とテストのコードの後始末に残すものの検査</summary>
/// <remarks>台本の worker を本物の WorkerClient で起動し TMPDIR を検査ごとの directory へ向ける手順</remarks>
public sealed partial class WorkerClientFacts
{
    /// <summary>期限で殺されても .NET の runtime が一時 directory に診断の socket と debugger の pipe を残さないこと</summary>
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

    /// <summary>応答を終えた worker は破棄で自分で終わりテストのコードが ProcessExit に置いた後始末が走ること</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_disposed_after_answering_ends_by_itself_and_runs_its_exit_time_cleanup()
    {
        using var fixture = new Fixture();
        var client = await fixture.StartAsync(fixture.ExitMarker);
        await Fixture.OpenAsync(client);

        client.Dispose();

        await Assert.That(File.Exists(fixture.ExitMarker)).IsTrue();

        // 片付けの途中の失敗を伝える呼び手が同じ worker をもう一度解放する可能性
        client.Dispose();
    }

    /// <summary>自分で終わり始めたまま猶予を過ぎても終わらない worker は破棄が殺して残さないこと</summary>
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

        // 殺すには process の一覧を数えるので時間がかかり猶予を与えずに殺しても後始末の短い worker は先に終了
        // 回数による猶予の確認
        await Assert.That(timing.Waits).IsEqualTo(2);
    }

    /// <summary>接続していない worker はテストのコードを動かしていないので破棄が猶予を与えずに殺すこと</summary>
    /// <returns>worker の停止まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_that_never_connected_is_killed_without_a_grace()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new Fixture();
        var timing = new HurriedExit();
        var client = await fixture.StartAsync(configure: launch =>
            fixture.NeverConnects(launch) with
            {
                Timing = timing,
            }
        );

        client.Dispose();

        await Assert.That(timing.Waits).IsEqualTo(1);
    }

    /// <summary>テストが stdout と stderr へ pipe に入り切らない量を書いても読み捨てて応答まで進むこと</summary>
    /// <returns>交換の結果まで含む非同期検査</returns>
    [Test]
    public async Task A_worker_writing_more_than_a_pipe_holds_still_answers()
    {
        using var fixture = new Fixture();
        using var client = await fixture.StartAsync(noise: 1 << 20);

        await Fixture.OpenAsync(client);
    }

    /// <summary>接続する前に終わった worker は期限を待たずに応答なしの終了として届くこと</summary>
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

    /// <summary>接続していない worker にも最初の要求の期限が効いて期限で止まること</summary>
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

    /// <summary>混んだ機でも worker を殺さずに自分で終わるまで待つ時計</summary>
    private sealed class PatientExit : WorkerTiming
    {
        /// <inheritdoc />
        public override TimeSpan ExitGrace => Patience.Limit;
    }

    /// <summary>worker が自分で終わるのはほとんど待たず殺した worker の終わりは十分に待つ時計</summary>
    private sealed class HurriedExit : WorkerTiming
    {
        /// <summary>
        /// worker の終わりを待った回数
        /// 猶予を与えてから殺した場合の回数は殺した後の待ちと合わせて 2
        /// </summary>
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
}
