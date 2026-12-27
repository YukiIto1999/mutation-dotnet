using System.Diagnostics;
using System.Globalization;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>切替 DLL を一度も使わない対象の、配備済みのテスト実行体による元の名簿の native 対照と単体検査</summary>
    /// <remarks>
    /// 元の build が配備したテスト実行体を server mode の新規 process で全件実行し、その名簿を各単体検査の元の build の名簿と一対一に照合させる。
    /// worker は元の UID の発見だけに使い、native 実行が発見済みの全 UID を一度ずつ記録したことを確かめる。照合できなければ、
    /// 単体ビルドの元の build が個別に通っても判定の基準にならないので、一件も検査せず対象の失敗にする。
    /// 結果が UID を記録する MTP の起動に限り、それ以外は worker の元の名簿を使う
    /// </remarks>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="layout">対象名に対応する保存先</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="artifact">変異の生成成果</param>
    /// <param name="discovery">元の成果物で発見だけを行う起動情報</param>
    /// <returns>単体検査後の対象結果か、対象の失敗。切替 DLL がある対象、基準経路が無い対象、照合を証明できない起動では不在</returns>
    private async Task<Result<TargetResult, PipelineFailure>?> DeployedOriginalAsync(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target,
        MutatedArtifact artifact,
        WorkerLaunchPlan discovery
    )
    {
        if (
            reference is null
            || artifact.Assembly is not null
            || target.TestRunner != NativeRunner.TestingPlatformApplication
        )
        {
            return null;
        }

        var launch = new NativeTestLaunch(
            NativeRunner.TestingPlatformApplication,
            target.Request.TestProjectPath,
            target.TestAssemblyPath,
            target.Request.Configuration
        );
        var started = Stopwatch.GetTimestamp();
        var discovered = await workerRuns
            .DiscoverOriginalAsync(discovery, session.Cancellation)
            .ConfigureAwait(false);
        if (session.Cancellation.IsCancellationRequested)
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        if (Replaced(target, InputScope.Deployed) is { } replaced)
            return Result.Failed<PipelineFailure>(replaced);
        if (discovered.IsFailed(out var notDiscovered, out var roster))
        {
            return notDiscovered;
        }

        var uids = roster.Ids;
        if (reference.ExpectedTestIds(launch, uids).IsFailed(out var notMapped, out var ids))
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.NativeBaselineFailed(
                    $"deployed-identity: {notMapped.Failure.Detail}"
                )
            );
        }

        var (output, diagnostics) = SourceFallback.Placement(
            session,
            $"source/{Guid.NewGuid():N}",
            "original"
        );
        var run = await reference
            .RunDeployedAsync(
                launch,
                session.Request.Execution.ExcludedTestTraits.IsEmpty ? [] : uids,
                diagnostics ?? output,
                diagnostics is null ? null : output,
                new RunLimits(SourceFallback.Timeout(session)),
                session.Cancellation
            )
            .ConfigureAwait(false);
        var baselineMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (
            session.Cancellation.IsCancellationRequested
            || run.Completion is NativeTestCompletion.Cancelled
        )
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        }

        if (Replaced(target, InputScope.Deployed) is { } redeployed)
        {
            return Result.Failed<PipelineFailure>(redeployed);
        }

        if (
            ReferenceJudgement.BaselineProblem(run, ids.Keys.ToHashSet(StringComparer.Ordinal)) is
            { } problem
        )
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.NativeBaselineFailed(
                    $"{problem.Reason}: {problem.Detail} (command: {string.Join(' ', run.Command)}, 終了コード: {run.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "なし"})".ReplaceLineEndings(
                        " "
                    )
                )
            );
        }

        var original = NativeRoster(run, uids, ids);
        session.Progress(
            new RunProgress.BaselineCompleted(baselineMs, original.Tests.Count)
            {
                ExcludedByTrait = roster.Excluded,
            }
        );
        return Result.Succeeded(
            await JudgeAsync(
                    new Judging(session, layout, target, artifact, original, Launch: null)
                    {
                        BaselineMs = baselineMs,
                    }
                )
                .ConfigureAwait(false)
        );
    }

    /// <summary>全件成功した native 実行を、発見した元の UID 順に復元した名簿</summary>
    /// <param name="run">重複のない全件成功の記録を持つ実行。テストごとの所要時間は記録に無いので、実行全体の所要時間だけを引き継ぐ</param>
    /// <param name="uids">発見順の UID</param>
    /// <param name="positions">対応を確認した結果の UID から発見順の位置への対応</param>
    /// <returns>被覆を持たない元のテストの名簿</returns>
    private static BaselineProfile NativeRoster(
        NativeTestRun run,
        IReadOnlyList<string> uids,
        Dictionary<string, int> positions
    )
    {
        var tests = new TestCaseInfo[uids.Count];
        foreach (var row in run.Results)
        {
            var index = positions[row.TestId];
            var uid = uids[index];
            tests[index] = new TestCaseInfo(new TestIndex(index), row.Name, 0, uid)
            {
                NativeId = uid,
            };
        }

        return new BaselineProfile(
            tests,
            new TestRoster(uids, new long[uids.Count]),
            CoverageMap.None,
            run.ElapsedMs
        )
        {
            HostPeakBytes = run.PeakBytes,
        };
    }
}
