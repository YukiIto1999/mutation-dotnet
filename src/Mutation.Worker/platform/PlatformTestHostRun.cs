using System.Diagnostics;
using Mutation.Platform;
using Mutation.Protocol;

namespace Mutation.Worker;

public sealed partial class PlatformTestHost
{
    /// <inheritdoc />
    public WorkerResponse Run(WorkerRequest.Run request)
    {
        var byId = Index().ById;
        if (Refusal(request.TestIds, byId) is { } refusal)
        {
            return refusal;
        }

        return Execute(request, request.TestIds.Select(id => byId[id]).ToArray());
    }

    /// <summary>全件の最終結果を対照の名簿で照合する新規ホストの走査</summary>
    /// <param name="request">全テストの完了を求める隔離実行</param>
    /// <param name="publish">CLI への途中結果の通知</param>
    /// <returns>名簿の一致を確認した判定</returns>
    internal WorkerResponse RunAll(
        WorkerRequest.Run request,
        Action<WorkerResponse.MatrixBatch> publish
    )
    {
        if (stuck is not null)
            return new WorkerResponse.Failed(stuck);
        if (request.MatrixRunId is not { } id)
            return Execute(request, null);
        if (
            !request.AllFailures
            || request.MutantId < 0
            || accessor.Preactivated != request.MutantId
        )
            return new WorkerResponse.Failed(
                "matrix receipts require the requested preactivated mutant"
            );
        return Execute(
            request,
            null,
            new PlatformMatrixStream(id, request.TestIds, accessor, publish)
        );
    }

    /// <summary>活性化した変異の実行観測</summary>
    /// <param name="request">判定に必要な証拠の指定</param>
    /// <param name="selection">テストの選択(全件走査では不在)</param>
    /// <param name="stream">同じ活性化区間の途中結果の報告先</param>
    /// <returns>実行の判定</returns>
    private WorkerResponse Execute(
        WorkerRequest.Run request,
        IReadOnlyList<DiscoveredTest>? selection,
        PlatformMatrixStream? stream = null
    )
    {
        var stopwatch = Stopwatch.StartNew();
        accessor.BeginRun(request);
        var run =
            unfilteredRoster is not null && request.RequireFullRoster
                ? FullSession(request.TestIds, !request.AllFailures, stream)
                : Session(selection, stopAtFirstFailure: !request.AllFailures);
        var tripped = accessor.TakeHitLimitTripped();
        var reached = accessor.TakeReached() || stream?.Reached == true;
        accessor.EndRun();
        if (request is { AllFailures: true, RequireFullRoster: true })
        {
            PlatformRoster.Results(request.TestIds, run);
        }

        var observation = new RunObservation(request.TestIds);
        foreach (var fault in run.Faults)
        {
            observation.Fault(fault);
        }

        foreach (var platformEvent in run.Events)
        {
            Observe(observation, platformEvent, tripped);
        }

        var response = RunOutcomes.Settle(
            observation,
            stopwatch.Elapsed.TotalMilliseconds,
            reached
        );
        return stream is not null && response is WorkerResponse.RunCompleted final
            ? final with
            {
                MatrixRunId = request.MatrixRunId,
            }
            : response;
    }

    /// <summary>
    /// 要求を受け付けない理由の応答
    /// 実行体が残っているか選択に問題があれば存在
    /// </summary>
    private WorkerResponse.Failed? Refusal(
        IReadOnlyList<string> testIds,
        Dictionary<string, DiscoveredTest> byId
    )
    {
        if (stuck is not null)
        {
            return new WorkerResponse.Failed(stuck);
        }

        return TestSelection.Problem(testIds, byId.ContainsKey) is { } problem
            ? new WorkerResponse.Failed(problem)
            : null;
    }

    /// <summary>実行対象の絞り込み前の名簿を照合する全件 session</summary>
    /// <remarks>選択のない session で TUnit が走らせない明示テストは名簿からも除外</remarks>
    /// <param name="expected">元の対照の名簿</param>
    /// <param name="stopAtFirstFailure">要求した UID の失敗を観測した時点で残りを打ち切るか</param>
    /// <param name="stream">選択前の名簿を照合した session の途中報告先</param>
    /// <returns>発見と実行の双方で帰属を確認するための観測</returns>
    private PlatformRun FullSession(
        IReadOnlyList<string> expected,
        bool stopAtFirstFailure,
        PlatformMatrixStream? stream = null
    ) =>
        unfilteredRoster!.Observe(
            expected,
            () => Session(null, stopAtFirstFailure, stream),
            stream
        );

    /// <summary>
    /// 一回の session の実行
    /// 実行体が戻らなければ以後の指示を断る印を残す処理
    /// </summary>
    private PlatformRun Session(
        IReadOnlyList<DiscoveredTest>? tests,
        bool stopAtFirstFailure,
        PlatformMatrixStream? stream = null,
        IReadOnlyList<string>? arguments = null
    )
    {
        var run = PlatformSession.Run(
            entryPoint,
            arguments ?? commonArguments,
            tests,
            stopAtFirstFailure,
            stream
        );
        if (run.Stuck)
        {
            stuck =
                "以前の実行でテスト実行体が終わらず自 process に残っているため、このホストでは実行できない";
        }

        return run;
    }

    /// <summary>server mode の実行状態一件の観測への記録</summary>
    /// <remarks>
    /// timed-out はテスト単位の時間予算の超過なので probe 上限超過と同じ扱い
    /// canceled は結果を得られなかったものとして開始だけを残す扱い
    /// </remarks>
    private static void Observe(
        RunObservation observation,
        PlatformEvent platformEvent,
        bool tripped
    )
    {
        var uid = platformEvent.Uid;
        if (platformEvent.IsFailure)
        {
            observation.Fail(
                uid,
                platformEvent.DisplayName,
                platformEvent.State == "timed-out"
                    || tripped
                    || platformEvent.Detail.Contains(
                        InjectionContract.HitLimitMarker,
                        StringComparison.Ordinal
                    )
            );
            return;
        }

        switch (platformEvent.State)
        {
            case "passed":
                observation.Pass(uid);
                break;
            case "skipped":
                observation.Skip(uid);
                break;
            default:
                observation.Start(uid);
                break;
        }
    }
}
