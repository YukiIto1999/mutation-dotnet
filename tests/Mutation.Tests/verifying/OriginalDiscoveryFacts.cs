using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>元の成果物での名簿の発見が使える名簿だけを返す検査</summary>
/// <remarks>
/// 発見に答える台本の worker
/// 発見だけで worker を閉じてテストは走らせない走行
/// </remarks>
public sealed class OriginalDiscoveryFacts
{
    /// <summary>発見した名簿と trait で除いた件数をそのまま返すこと</summary>
    /// <returns>worker の発見を含む非同期検査</returns>
    [Test]
    public async Task The_discovered_roster_keeps_its_order_and_the_excluded_count()
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(
                new WorkerResponse.Discovered(["B", "A"]) { Excluded = 2 }
            )
        );

        var discovered = await new WorkerRuns(run.Launch.Host).DiscoverOriginalAsync(
            run.Launch,
            CancellationToken.None
        );

        await Assert.That(discovered.IsFailed(out _, out var roster)).IsFalse();
        await Assert.That(string.Join(',', roster!.Ids)).IsEqualTo("B,A");
        await Assert.That(roster.Excluded).IsEqualTo(2);
    }

    /// <summary>空白の識別子か重複した識別子を含む発見はテストを一意に指せないので理由付きの失敗にすること</summary>
    /// <param name="ids">worker が返す識別子(, で区切った値)</param>
    /// <returns>worker の発見を含む非同期検査</returns>
    [Test]
    [Arguments("A,A")]
    [Arguments("A, ")]
    [Arguments(",A")]
    public async Task Blank_or_repeated_identities_fail_the_discovery(string ids)
    {
        using var run = new ScriptedWorkerRun(
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(ids.Split(',')))
        );

        var discovered = await new WorkerRuns(run.Launch.Host).DiscoverOriginalAsync(
            run.Launch,
            CancellationToken.None
        );

        await Assert.That(discovered.IsFailed(out var failure, out _)).IsTrue();
        await Assert
            .That((failure.Failure as PipelineFailure.WorkerFailed)?.Reason)
            .IsNotNullOrEmpty();
    }
}
