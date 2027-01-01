using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>原本を写し直した作業領域への変異の適用・build・テストの実行と判定</summary>
    /// <remarks>
    /// 識別子で絞った実行では変異で消えたテストは黙って実行から外れ増えたテストは実行なし
    /// どちらのテストも結果に現れないので変異の実行が元と同じ識別子の組を記録したときだけの判定
    /// </remarks>
    private async Task<ReferenceResult> MutateAsync(
        ReferenceTrial judgement,
        NativeTestRun baseline,
        IReadOnlySet<string>? expected,
        Action<string> progress,
        bool incremental,
        CancellationToken cancellation
    )
    {
        progress("変異を当てた source の build");
        var built = await BuildMutantAsync(judgement, "mutant", incremental, cancellation)
            .ConfigureAwait(false);
        if (built.IsFailed(out var first, out _) && Unattributed(first.Failure))
        {
            progress("変異の build の失敗が変異によるかの確かめ");
            built = await ConfirmFailureAsync(judgement, first.Failure, incremental, cancellation)
                .ConfigureAwait(false);
        }

        if (built.IsFailed(out var failed, out var launch))
        {
            return judgement.Recorded(
                baseline,
                null,
                failed.Failure,
                BuildFailureVerdict(failed.Failure)
            );
        }

        if (launch != judgement.Launch)
        {
            return judgement.Recorded(
                baseline,
                null,
                null,
                new ReferenceVerdict.Unjudged(
                    "launch-changed",
                    "変異の build のテストの起動の特定が元の build と異なる"
                )
            );
        }

        progress("変異の build のテストを新規 process で実行");
        var run = await RunMutantAsync(
                judgement,
                launch,
                MemoryJudgement.Limit(baseline.PeakBytes),
                incremental,
                cancellation
            )
            .ConfigureAwait(false);
        var selected =
            expected
            ?? (
                judgement.Request.RosterSelection is null
                    ? null
                    : baseline.Results.Select(test => test.TestId).ToHashSet(StringComparer.Ordinal)
            );
        return judgement.Recorded(
            baseline,
            run,
            null,
            ReferenceJudgement.Judge(baseline, run, selected)
        );
    }

    /// <summary>
    /// 変異の build のテストの起動
    /// 候補群では作業領域での増分 build で単独では原本を写し直した build
    /// </summary>
    /// <param name="judgement">一件の変異の判定の文脈</param>
    /// <param name="phase">binlog の置き場の名前</param>
    /// <param name="incremental">元の build を済ませた作業領域で増分 build するか</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>変異の build のテストの起動か段階の名前付きの失敗</returns>
    private async Task<Result<NativeTestLaunch, ReferenceFailure>> BuildMutantAsync(
        ReferenceTrial judgement,
        string phase,
        bool incremental,
        CancellationToken cancellation
    )
    {
        if (incremental)
        {
            return await BuildInPlaceAsync(judgement, phase, cancellation).ConfigureAwait(false);
        }

        return Launched(
            await MaterializeAndBuildAsync(
                    judgement.Layout,
                    judgement.Mutant,
                    judgement.Projects,
                    BuildEvidence(judgement.Request, phase),
                    judgement.Control,
                    judgement.Request.Timeout,
                    cancellation
                )
                .ConfigureAwait(false)
        );
    }

    /// <summary>
    /// 変異の build の失敗の判定
    /// 変異に帰属した段階なら compile error で他の段階なら未判定
    /// </summary>
    private static ReferenceVerdict BuildFailureVerdict(ReferenceFailure failure) =>
        failure.Stage is IReferenceBuilds.BuildStage or IReferenceBuilds.ReproducedStage
            ? new ReferenceVerdict.CompileError(failure.Detail)
            : new ReferenceVerdict.Unjudged($"mutant-{failure.Stage}", failure.Detail);

    /// <summary>
    /// 変異の build のテストの実行
    /// 候補群では次の変異と共有する作業領域の状態の片付けも実施
    /// </summary>
    /// <param name="judgement">一件の変異の判定の文脈</param>
    /// <param name="launch">変異の build のテストの起動の特定</param>
    /// <param name="memoryLimitBytes">元の build の実測から決めた常駐メモリの上限</param>
    /// <param name="incremental">候補群が共有する作業領域で実行するか</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>変異の build のテストの実行</returns>
    private Task<NativeTestRun> RunMutantAsync(
        ReferenceTrial judgement,
        NativeTestLaunch launch,
        long? memoryLimitBytes,
        bool incremental,
        CancellationToken cancellation
    ) =>
        incremental
            ? RunSettledAsync(
                judgement.Request,
                judgement.Layout,
                launch,
                "mutant",
                memoryLimitBytes,
                cancellation
            )
            : RunTestsAsync(judgement.Request, launch, "mutant", memoryLimitBytes, cancellation);

    /// <summary>元の build を済ませた作業領域の文書に編集を当てた増分 build と文書の書き戻し</summary>
    /// <remarks>
    /// 写し直さずに同じ作業領域で build して終わったら行う原本の内容の書き戻し
    /// 書き戻しで更新時刻が進むので次の変異の増分 build では戻した文書も再度 compile
    /// 書き戻せなかった場合に次の変異が前の編集を引き継がないよう原本から行う作業領域の写し直し
    /// </remarks>
    /// <param name="judgement">一件の変異の判定の文脈</param>
    /// <param name="phase">binlog の置き場の名前</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>元の build のテストの起動か段階の名前付きの失敗</returns>
    private async Task<Result<NativeTestLaunch, ReferenceFailure>> BuildInPlaceAsync(
        ReferenceTrial judgement,
        string phase,
        CancellationToken cancellation
    )
    {
        if (workspaces.Apply(judgement.Layout, judgement.Mutant).IsFailed(out var unapplied, out _))
        {
            return Result.Failed(unapplied.Failure);
        }

        var failure = await builds
            .RebuildAsync(
                judgement.Projects,
                BuildEvidence(judgement.Request, phase),
                judgement.Control,
                judgement.Request.Timeout,
                cancellation
            )
            .ConfigureAwait(false);
        if (
            workspaces.Restore(judgement.Layout, judgement.Mutant.DocumentPath) is { } unrestored
            && workspaces.Materialize(judgement.Layout).IsFailed(out _, out _)
        )
        {
            return Result.Failed(unrestored);
        }

        return failure is null ? Result.Succeeded(judgement.Launch) : Result.Failed(failure);
    }

    /// <summary>build の成果のテストの起動</summary>
    private static Result<NativeTestLaunch, ReferenceFailure> Launched(
        Result<ReferenceBuild, ReferenceFailure> built
    )
    {
        if (built.IsFailed(out var failed, out var build))
        {
            return Result.Failed(failed.Failure);
        }

        return Result.Succeeded(build.Launch);
    }
}
