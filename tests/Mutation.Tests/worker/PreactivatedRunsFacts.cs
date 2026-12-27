extern alias mutationWorker;

using mutationWorker::Mutation.Protocol;
using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変異が名簿を変えたときの、無変異の名簿の識別子で求めた実行の検査</summary>
public sealed class PreactivatedRunsFacts
{
    /// <summary>求めたテストが変異の下の名簿に無ければ、変異後の全テストを走らせ、応答にその名簿を添えること</summary>
    [Test]
    public async Task A_vanished_test_makes_the_whole_mutated_roster_run()
    {
        using var host = new RecordingHost("a", "b'");

        var response = PreactivatedRuns.Run(
            host,
            new WorkerRequest.Run(1, ["a", "b"]) { RequireFullRoster = true }
        );

        await Assert.That(host.Requested).IsEqualTo("a,b'");
        await Assert
            .That(string.Join(',', ((WorkerResponse.RunCompleted)response).MutatedRoster ?? []))
            .IsEqualTo("a,b'");
    }

    /// <summary>後に全体の実行が控える部分の要求では、求めたテストが消えても何も走らせずに失敗とすること</summary>
    [Test]
    public async Task A_vanished_test_of_a_partial_run_fails_without_running_anything()
    {
        using var host = new RecordingHost("a", "b'");

        var response = PreactivatedRuns.Run(
            host,
            new WorkerRequest.Run(1, ["b"]) { Partial = true }
        );

        await Assert.That(response).IsTypeOf<WorkerResponse.Failed>();
        await Assert.That(host.Requested).IsNull();
    }

    /// <summary>名簿に残るテストだけを求めた部分の要求は、そのまま走らせること</summary>
    [Test]
    public async Task A_partial_run_of_remaining_tests_runs_only_them()
    {
        using var host = new RecordingHost("a", "b'");

        var response = PreactivatedRuns.Run(
            host,
            new WorkerRequest.Run(1, ["a"]) { Partial = true }
        );

        await Assert.That(host.Requested).IsEqualTo("a");
        await Assert.That(((WorkerResponse.RunCompleted)response).MutatedRoster).IsNull();
    }

    /// <summary>発見の名簿を固定し、走らせたテストを記録するホスト</summary>
    private sealed class RecordingHost(params string[] roster) : ITestHost
    {
        /// <summary>走らせたテストの識別子。走らせていなければ不在</summary>
        internal string? Requested { get; private set; }

        /// <inheritdoc />
        public int Excluded => 0;

        /// <inheritdoc />
        public IReadOnlyList<string> Discover() => roster;

        /// <inheritdoc />
        public WorkerResponse Run(WorkerRequest.Run request)
        {
            Requested = string.Join(',', request.TestIds);
            return new WorkerResponse.RunCompleted(
                WorkerContract.OutcomeSurvived,
                null,
                request.TestIds.Count,
                1
            );
        }

        /// <inheritdoc />
        public WorkerResponse Baseline(WorkerRequest.Baseline request) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public WorkerResponse SerialControl(WorkerRequest.SerialControl request) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public WorkerResponse Step(WorkerRequest.Step request) => throw new NotSupportedException();

        /// <inheritdoc />
        public void Dispose()
        {
            // 解放するものを持たない
        }
    }
}
