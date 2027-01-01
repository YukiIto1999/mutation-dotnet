using System.Diagnostics;
using System.Globalization;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>切替 DLL を一度も使わない対象で配備済みのテスト実行体による元の名簿の native 対照と単体検査</summary>
    /// <remarks>
    /// 元の build が配備したテスト実行体を server mode の新規 process で全件実行
    /// 全件実行で得た名簿と各単体検査での元の build の名簿との一対一の照合
    /// worker は元の UID の発見だけに使い native 実行が発見済みの全 UID を一度ずつ記録したことを確認
    /// 照合できなければ単体ビルドの元の build が個別に通っても判定の基準にならないので一件も検査せず対象の失敗として処理
    /// 対象は結果が UID を記録する MTP の起動だけ
    /// それ以外の起動では worker の元の名簿を使用
    /// </remarks>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="layout">対象名に対応する保存先</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="artifact">変異の生成成果</param>
    /// <param name="discovery">元の成果物で発見だけを行う起動情報</param>
    /// <returns>
    /// 単体検査後の対象結果か対象の失敗
    /// 切替 DLL がある対象・基準経路が無い対象・照合を証明できない起動では不在
    /// </returns>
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
        var discovered = await DiscoverAsync(reference, session, target, launch, discovery)
            .ConfigureAwait(false);
        if (discovered.IsFailed(out var undiscovered, out var found))
        {
            return undiscovered;
        }

        var (roster, ids) = found;
        var uids = roster.Ids;
        var run = await RunOriginalAsync(reference, session, launch, uids).ConfigureAwait(false);
        var baselineMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (Unusable(session, target, run, ids) is { } unusable)
        {
            return Result.Failed<PipelineFailure>(unusable);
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

    /// <summary>worker による元の UID の発見と native 実行の結果が記録する識別子への対応</summary>
    /// <param name="reference">基準経路</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="launch">配備済みのテスト実行体の起動の特定</param>
    /// <param name="discovery">元の成果物で発見だけを行う起動情報</param>
    /// <returns>
    /// 成功時は発見した名簿と対応の組(記録される識別子から発見順の位置への対応)
    /// 失敗時は取り消しか入力の置き換えか発見や対応の失敗
    /// </returns>
    private async Task<
        Result<(DiscoveredRoster Roster, Dictionary<string, int> Ids), PipelineFailure>
    > DiscoverAsync(
        ReplayReference reference,
        PipelineSession session,
        PreparedTarget target,
        NativeTestLaunch launch,
        WorkerLaunchPlan discovery
    )
    {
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

        if (reference.ExpectedTestIds(launch, roster.Ids).IsFailed(out var notMapped, out var ids))
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.NativeBaselineFailed(
                    $"deployed-identity: {notMapped.Failure.Detail}"
                )
            );
        }

        return Result.Succeeded((roster, ids));
    }

    /// <summary>
    /// 配備済みのテスト実行体を新規 process で実行して元の名簿を決める処理
    /// trait で除いたテストがあれば発見した名簿への絞り込み
    /// </summary>
    /// <param name="reference">基準経路</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="launch">配備済みのテスト実行体の起動の特定</param>
    /// <param name="uids">発見順の UID</param>
    /// <returns>実行の観測</returns>
    private static Task<NativeTestRun> RunOriginalAsync(
        ReplayReference reference,
        PipelineSession session,
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    )
    {
        var (output, diagnostics) = SourceFallback.Placement(
            session,
            $"source/{Guid.NewGuid():N}",
            "original"
        );
        return reference.RunDeployedAsync(
            launch,
            session.Request.Execution.ExcludedTestTraits.IsEmpty ? [] : uids,
            diagnostics ?? output,
            diagnostics is null ? null : output,
            new RunLimits(SourceFallback.Timeout(session)),
            session.Cancellation
        );
    }

    /// <summary>
    /// 元の native 実行を判定の基準にできない理由
    /// 取り消し・入力の置き換え・全件成功の不成立の順での確認(基準にできれば不在)
    /// </summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="run">元の native 実行</param>
    /// <param name="ids">記録される識別子から発見順の位置への対応</param>
    /// <returns>対象の失敗か不在</returns>
    private static PipelineFailure? Unusable(
        PipelineSession session,
        PreparedTarget target,
        NativeTestRun run,
        Dictionary<string, int> ids
    )
    {
        if (
            session.Cancellation.IsCancellationRequested
            || run.Completion is NativeTestCompletion.Cancelled
        )
        {
            return new PipelineFailure.Interrupted();
        }

        if (Replaced(target, InputScope.Deployed) is { } redeployed)
        {
            return redeployed;
        }

        return
            ReferenceJudgement.BaselineProblem(run, ids.Keys.ToHashSet(StringComparer.Ordinal))
                is { } problem
            ? NativeBaselineFailure(run, problem)
            : null;
    }

    /// <summary>
    /// 元の native 実行を判定の基準に使えない失敗
    /// 理由に実行の command と終了コードを添えた一行
    /// </summary>
    /// <param name="run">元の native 実行</param>
    /// <param name="problem">基準に使えない理由</param>
    /// <returns>対象の失敗</returns>
    private static PipelineFailure.NativeBaselineFailed NativeBaselineFailure(
        NativeTestRun run,
        ReferenceVerdict.Unjudged problem
    ) =>
        new(
            $"{problem.Reason}: {problem.Detail} (command: {string.Join(' ', run.Command)}, 終了コード: {run.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "なし"})".ReplaceLineEndings(
                " "
            )
        );

    /// <summary>全件成功した native 実行を元の UID の発見順に復元した名簿</summary>
    /// <param name="run">
    /// 重複のない全件成功の記録を持つ実行
    /// テストごとの所要時間は記録に無いので引き継ぐのは実行全体の所要時間だけ
    /// </param>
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
