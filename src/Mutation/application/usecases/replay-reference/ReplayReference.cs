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
            return Result.Failed(new ReferenceFailure("request", "テストの識別子の指定は変異の鍵の指定と併せて使う"));
        }

        progress("元の source を作業領域へ複写");
        var prepared = workspaces.Prepare(
            request.Roots,
            request.Scratch,
            [request.Projects.ProjectPath, request.Projects.TestProjectPath]
        );
        if (prepared.IsFailed(out var failed, out var layout))
        {
            return failed;
        }

        try
        {
            return await ExecuteInAsync(request, layout, progress, cancellation).ConfigureAwait(false);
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
        var built = await MaterializeAndBuildAsync(
                layout,
                null,
                projects,
                BuildEvidence(request, "baseline"),
                request.Timeout,
                cancellation
            )
            .ConfigureAwait(false);
        if (built.IsFailed(out var failed, out var baseline))
        {
            return OriginalBuildFailure(layout, failed.Failure);
        }

        if (workspaces.CheckIgnoredInputs(layout, baseline.BinlogPath, request.Output) is { } inputFailure)
        {
            return Result.Failed(inputFailure);
        }

        IReadOnlySet<string> documents;
        if (request.SelectedDocument is { } document)
        {
            var relative = Path.GetRelativePath(layout.Base, document);
            if (!layout.Files.Contains(relative, StringComparer.Ordinal))
            {
                return Result.Failed(new ReferenceFailure("select", $"単体変異の文書を作業領域に複写できていない: {relative}"));
            }
            documents = new HashSet<string>(StringComparer.Ordinal) { layout.ToWorkspace(document) };
        }
        else
        {
            documents = layout.WorkspaceFiles;
        }
        var candidates = mutants.Enumerate(baseline.Sut, documents, request.Operators);
        if (request.MutantKey is not { } key)
        {
            var path = reports.WriteCandidates(request.Output, new ReferenceCatalog(request.Projects, layout, candidates));
            return Result.Succeeded<ReferenceOutcome>(
                new ReferenceOutcome.Listed(path, candidates.Count, candidates.Count(c => c.Key is not null))
            );
        }

        var matches = candidates.Where(c => c.Key == key).Take(2).ToArray();
        if (matches is not [var mutant])
        {
            return Result.Failed(new ReferenceFailure("select", $"鍵 {key} の候補が現在の source で一意に決まらない"));
        }

        var judgement = new ReferenceTrial(request, layout, projects, mutant, baseline.Launch);
        return await JudgeAsync(judgement, progress, cancellation).ConfigureAwait(false);
    }

    /// <summary>元の build に失敗したため無視対象を照合できなかった場合の案内</summary>
    /// <param name="layout">複写から除いた無視対象を持つ配置</param>
    /// <param name="failure">元の build の失敗</param>
    /// <returns>無視対象の照合不能を必要に応じて添えた元の build の失敗</returns>
    private static Result<ReferenceOutcome, ReferenceFailure> OriginalBuildFailure(ReferenceLayout layout, ReferenceFailure failure)
    {
        if (layout.IgnoredPaths.Count == 0 || failure.Stage == "cancelled")
        {
            return Result.Failed(failure);
        }

        var first = Path.GetRelativePath(layout.Base, layout.IgnoredPaths[0]);
        return Result.Failed(failure with
        {
            Detail = $"{failure.Detail}{Environment.NewLine}Git の無視対象 ('{first}' など) が隔離した build で再生成されるか照合できない。秘密でない fixture は Git の無視対象から外す",
        });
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
                    new ReferenceFailure("select", $"{judgement.Launch.Runner} はテスト識別子による選択を受け付けない")
                );
            }

            if (tests.ExpectedTestIds(judgement.Launch, request.TestUids).IsFailed(out var unmapped, out var ids))
            {
                return unmapped;
            }

            expected = ids;
        }

        progress("元の build のテストを新規 process で実行");
        var baseline = await RunTestsAsync(judgement, judgement.Launch, "baseline", cancellation).ConfigureAwait(false);
        var result = ReferenceJudgement.BaselineProblem(baseline, expected) is { } problem
            ? judgement.Recorded(baseline, null, null, problem)
            : await MutateAsync(judgement, baseline, expected, progress, cancellation).ConfigureAwait(false);
        var path = reports.WriteResult(request.Output, result);
        return Result.Succeeded<ReferenceOutcome>(new ReferenceOutcome.Judged(result.Verdict, path) { Observation = result });
    }

    /// <summary>原本を写し直した作業領域への変異の適用、build、テストの実行と判定</summary>
    private async Task<ReferenceResult> MutateAsync(
        ReferenceTrial judgement,
        NativeTestRun baseline,
        IReadOnlySet<string>? expected,
        Action<string> progress,
        CancellationToken cancellation
    )
    {
        progress("変異を当てた source の build");
        var built = await MaterializeAndBuildAsync(
                judgement.Layout,
                judgement.Mutant,
                judgement.Projects,
                BuildEvidence(judgement.Request, "mutant"),
                judgement.Request.Timeout,
                cancellation
            )
            .ConfigureAwait(false);
        if (built.IsFailed(out var failed, out var mutated))
        {
            ReferenceVerdict verdict = failed.Failure.Stage == IReferenceBuilds.BuildStage
                ? new ReferenceVerdict.CompileError(failed.Failure.Detail)
                : new ReferenceVerdict.Unjudged($"mutant-{failed.Failure.Stage}", failed.Failure.Detail);
            return judgement.Recorded(baseline, null, failed.Failure, verdict);
        }

        if (mutated.Launch != judgement.Launch)
        {
            return judgement.Recorded(
                baseline,
                null,
                null,
                new ReferenceVerdict.Unjudged("launch-changed", "変異の build のテストの起動の特定が元の build と異なる")
            );
        }

        progress("変異の build のテストを新規 process で実行");
        var run = await RunTestsAsync(judgement, mutated.Launch, "mutant", cancellation).ConfigureAwait(false);
        return judgement.Recorded(baseline, run, null, ReferenceJudgement.Judge(baseline, run, expected));
    }

    /// <summary>テストの実行一回</summary>
    private Task<NativeTestRun> RunTestsAsync(
        ReferenceTrial judgement,
        NativeTestLaunch launch,
        string phase,
        CancellationToken cancellation
    ) =>
        tests.RunAsync(
            launch,
            judgement.Request.TestUids,
            Path.Combine(BuildEvidence(judgement.Request, phase), "results"),
            judgement.Request.DiagnosticOutput is null ? null
                : Path.Combine(judgement.Request.Output, "reference", "evidence", phase, "results"),
            judgement.Request.Timeout,
            cancellation
        );

    /// <summary>元の project の作業領域での位置</summary>
    private static TargetProjects InWorkspace(TargetProjects projects, ReferenceLayout layout) =>
        projects with { ProjectPath = layout.ToWorkspace(projects.ProjectPath), TestProjectPath = layout.ToWorkspace(projects.TestProjectPath) };

    /// <summary>単体検査の build ごとの binlog の置き場</summary>
    private static string BuildEvidence(ReferenceRequest request, string phase) =>
        Path.Combine(request.DiagnosticOutput ?? Path.Combine(request.Output, "reference", "evidence"), phase);
}
