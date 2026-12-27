using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.ShardedBaselineScript;

namespace Mutation.Tests;

/// <summary>複数 shard の session の所要時間から全テストの所要時間を決めることの検査</summary>
/// <remarks>台本に基づく実 process の worker による観測</remarks>
public sealed class BaselineSessionFacts
{
    /// <summary>session の所要時間を返さないテストの連番</summary>
    private const int UnmeasuredTest = 5;

    /// <summary>台本の worker がテスト一件の session に返すミリ秒単位の所要時間</summary>
    private const double SessionMs = 3;

    /// <summary>どの shard も session の所要時間を測れたときだけその合計を使い、測れない shard があればテストごとの合計を使うことの検査</summary>
    /// <param name="unmeasured">session の所要時間を返さないテストの連番。全て返すならテストの件数</param>
    /// <returns>worker の終了まで含む非同期検査</returns>
    [Test]
    [Arguments(TestCount)]
    [Arguments(UnmeasuredTest)]
    public async Task Sharded_sessions_add_up_only_when_every_shard_measured_its_own(int unmeasured)
    {
        using var run = new ScriptedWorkerRun([
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(AllIds())),
            .. BaselineScript(Enumerable.Range(0, TestCount))
                .Select(
                    (scripted, test) =>
                        test == unmeasured ? scripted : (scripted.Key, WithSession(scripted.Answer))
                ),
        ]);

        var execution = await run.BaselineAsync(Concurrency);

        await Assert.That(execution.Outcome.IsFailed(out _, out var profile)).IsFalse();
        await Assert
            .That(profile!.SuiteMs)
            .IsEqualTo(
                unmeasured == TestCount
                    ? TestCount * SessionMs
                    : profile.Tests.Sum(test => test.BaselineMs)
            );
    }

    /// <summary>基準観測の応答への session の所要時間の付与</summary>
    /// <param name="answer">台本の基準観測の応答</param>
    /// <returns>session の所要時間を持つ応答</returns>
    private static WorkerResponse WithSession(WorkerResponse answer) =>
        (WorkerResponse.Baselined)answer with
        {
            SessionMs = SessionMs,
        };
}
