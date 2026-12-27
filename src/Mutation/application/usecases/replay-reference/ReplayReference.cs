using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>変異一件を元のソースへ直接当て、利用側まで通常の build をして新規 process でテストする基準経路</summary>
/// <remarks>
/// 元の root 群を隔離した作業領域へ写し、無変異の build と全テストの実行を先に行う。
/// 変異の build は同じ原本を同じ path へ写し直した作業領域で行い、元の build の成果物や process を共有しない
/// </remarks>
/// <param name="workspaces">作業領域の複写と編集</param>
/// <param name="builds">通常の build と対象の特定</param>
/// <param name="mutants">候補の列挙</param>
/// <param name="tests">新規 process でのテストの実行</param>
/// <param name="reports">一覧と判定の書き出し</param>
public sealed partial class ReplayReference(
    IReferenceWorkspaces workspaces,
    IReferenceBuilds builds,
    IReferenceMutants mutants,
    INativeTestRuns tests,
    IReferenceReports reports
)
{
    /// <summary>基準経路の一回の操作</summary>
    /// <param name="request">操作の入力</param>
    /// <param name="progress">段階の開始の通知</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>一覧か判定、または準備の失敗</returns>
    public async Task<Result<ReferenceOutcome, ReferenceFailure>> ExecuteAsync(
        ReferenceRequest request,
        Action<string> progress,
        CancellationToken cancellation
    )
    {
        if (request.TestUids.Count > 0 && request.MutantKey is null)
        {
            return Result.Failed(
                new ReferenceFailure("request", "テストの識別子の指定は変異の鍵の指定と併せて使う")
            );
        }

        progress("元の source を作業領域へ複写");
        var prepared = workspaces.Prepare(
            request.Roots,
            request.Scratch,
            request.CopiedProjects,
            request.OmittedIgnored,
            request.OutputRoot
        );
        if (prepared.IsFailed(out var failed, out var layout))
        {
            return failed;
        }

        try
        {
            return await ExecuteInAsync(request, layout, progress, cancellation)
                .ConfigureAwait(false);
        }
        finally
        {
            if (!request.KeepWorkspace)
            {
                workspaces.Remove(layout);
            }
        }
    }

    /// <summary>用意した作業領域での元の build、候補の列挙、一覧か判定</summary>
    private async Task<Result<ReferenceOutcome, ReferenceFailure>> ExecuteInAsync(
        ReferenceRequest request,
        ReferenceLayout layout,
        Action<string> progress,
        CancellationToken cancellation
    )
    {
        var projects = InWorkspace(request.Projects, layout);
        progress("元の source の build");
        var built = await BuildOriginalAsync(request, layout, projects, cancellation)
            .ConfigureAwait(false);
        if (built.IsFailed(out var failed, out var baseline))
        {
            return failed;
        }

        IReadOnlySet<string> documents;
        if (request.SelectedDocument is { } document)
        {
            if (CopiedDocument(layout, document).IsFailed(out var uncopied, out var path))
            {
                return uncopied;
            }
            documents = new HashSet<string>(StringComparer.Ordinal) { path };
        }
        else
        {
            documents = layout.WorkspaceFiles;
        }
        var candidates = mutants.Enumerate(baseline.Sut, documents, request.Operators);
        if (request.MutantKey is not { } key)
        {
            var path = reports.WriteCandidates(
                request.Output,
                new ReferenceCatalog(request.Projects, layout, candidates)
            );
            return Result.Succeeded<ReferenceOutcome>(
                new ReferenceOutcome.Listed(
                    path,
                    candidates.Count,
                    candidates.Count(c => c.Key is not null)
                )
            );
        }

        if (candidates.FirstOrDefault(c => c.Key == key) is not { } mutant)
        {
            return Result.Failed(
                new ReferenceFailure("select", $"鍵 {key} の候補が現在の source に無い")
            );
        }

        var judgement = new ReferenceTrial(
            request,
            layout,
            projects,
            mutant,
            baseline.Launch,
            baseline.BinlogPath
        );
        return await JudgeAsync(judgement, progress, cancellation).ConfigureAwait(false);
    }

    /// <summary>元と変異の build の実行と判定の書き出し</summary>
    private async Task<Result<ReferenceOutcome, ReferenceFailure>> JudgeAsync(
        ReferenceTrial judgement,
        Action<string> progress,
        CancellationToken cancellation
    )
    {
        var request = judgement.Request;
        IReadOnlySet<string>? expected = null;
        if (request.TestUids.Count > 0)
        {
            if (!judgement.Launch.SelectsByUid)
            {
                return Result.Failed(
                    new ReferenceFailure(
                        "select",
                        $"{judgement.Launch.Runner} はテスト識別子による選択を受け付けない"
                    )
                );
            }

            if (
                tests
                    .ExpectedTestIds(judgement.Launch, request.TestUids)
                    .IsFailed(out var unmapped, out var ids)
            )
            {
                return unmapped;
            }

            expected = ids.Keys.ToHashSet(StringComparer.Ordinal);
        }

        progress("元の build のテストを新規 process で実行");
        var baseline = await RunTestsAsync(
                request,
                judgement.Launch,
                "baseline",
                null,
                cancellation
            )
            .ConfigureAwait(false);
        var result = BaselineProblem(
            tests,
            request.ObservedTests,
            judgement.Launch,
            baseline,
            expected,
            out var positions
        )
            is { } problem
            ? judgement.Recorded(baseline, null, null, problem)
            : await MutateAsync(
                    judgement,
                    baseline,
                    expected,
                    progress,
                    incremental: false,
                    cancellation
                )
                .ConfigureAwait(false);
        var path = reports.WriteResult(request.Output, result);
        return Result.Succeeded<ReferenceOutcome>(
            new ReferenceOutcome.Judged(result, path) { RosterPositions = positions }
        );
    }

    /// <summary>原本を写し直した作業領域への変異の適用、build、テストの実行と判定</summary>
    /// <remarks>
    /// 識別子で絞った実行では、変異で消えたテストは黙って実行から外れ、増えたテストは実行されない。
    /// どちらも結果に現れないので、変異の実行が元と同じ識別子の組を記録したときだけ判定する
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
        var built = incremental
            ? await BuildInPlaceAsync(judgement, cancellation).ConfigureAwait(false)
            : Launched(
                await MaterializeAndBuildAsync(
                        judgement.Layout,
                        judgement.Mutant,
                        judgement.Projects,
                        BuildEvidence(judgement.Request, "mutant"),
                        judgement.Control,
                        judgement.Request.Timeout,
                        cancellation
                    )
                    .ConfigureAwait(false)
            );
        if (built.IsFailed(out var failed, out var launch))
        {
            ReferenceVerdict verdict =
                failed.Failure.Stage == IReferenceBuilds.BuildStage
                    ? new ReferenceVerdict.CompileError(failed.Failure.Detail)
                    : new ReferenceVerdict.Unjudged(
                        $"mutant-{failed.Failure.Stage}",
                        failed.Failure.Detail
                    );
            return judgement.Recorded(baseline, null, failed.Failure, verdict);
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
        var memoryLimitBytes = MemoryJudgement.Limit(baseline.PeakBytes);
        var run = incremental
            ? await RunSettledAsync(
                    judgement.Request,
                    judgement.Layout,
                    launch,
                    "mutant",
                    memoryLimitBytes,
                    cancellation
                )
                .ConfigureAwait(false)
            : await RunTestsAsync(
                    judgement.Request,
                    launch,
                    "mutant",
                    memoryLimitBytes,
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

    /// <summary>元の build を済ませた作業領域の文書に編集を当てた増分 build と、文書の書き戻し</summary>
    /// <remarks>
    /// 写し直さずに同じ作業領域で build し、終わったら原本の内容を書き戻す。書き戻しは更新時刻を進めるので、次の変異の増分 build は戻した文書も compile し直す。
    /// 書き戻せなければ作業領域を原本から写し直し、次の変異が前の編集を引き継がないようにする
    /// </remarks>
    /// <param name="judgement">一件の変異の判定の文脈</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>元の build のテストの起動か、段階の名前付きの失敗</returns>
    private async Task<Result<NativeTestLaunch, ReferenceFailure>> BuildInPlaceAsync(
        ReferenceTrial judgement,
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
                BuildEvidence(judgement.Request, "mutant"),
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

    /// <summary>元の project の作業領域での位置</summary>
    private static TargetProjects InWorkspace(TargetProjects projects, ReferenceLayout layout) =>
        projects with
        {
            ProjectPath = layout.ToWorkspace(projects.ProjectPath),
            TestProjectPath = layout.ToWorkspace(projects.TestProjectPath),
        };

    /// <summary>単体検査の build ごとの binlog の置き場</summary>
    private static string BuildEvidence(ReferenceRequest request, string phase) =>
        Path.Combine(
            request.DiagnosticOutput ?? Path.Combine(request.Output, "reference", "evidence"),
            phase
        );
}
