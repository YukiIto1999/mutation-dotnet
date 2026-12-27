using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>単体ソース候補群が共有する、原本の複写、元の build、候補の選択、元の全テストの実行</summary>
    /// <remarks>
    /// 集約走行専用。単独の reference は変異ごとに元の build と元のテストをやり直す <see cref="ExecuteAsync"/> を使う。
    /// 候補の一覧は元の build の compile から、選んだ文書と演算子の和について一度だけ列挙し、
    /// 各変異の文書と演算子に絞ってから鍵の一意な一致を求める。元のテストは選べた候補があるときだけ全件を一度実行する。
    /// 失敗した場合は作業 directory を消し、どの変異の判定も作らない
    /// </remarks>
    /// <param name="request">共有する元の build とテストの入力。鍵もテスト識別子も持たない</param>
    /// <param name="members">候補群</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>破棄で作業 directory を消す候補群か、元の build を共有できない失敗</returns>
    internal async Task<Result<ReferenceCohort, ReferenceFailure>> OpenCohortAsync(
        ReferenceRequest request,
        IReadOnlyList<CohortMember> members,
        CancellationToken cancellation
    )
    {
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

        ReferenceCohort? opened = null;
        try
        {
            var projects = InWorkspace(request.Projects, layout);
            var built = await BuildOriginalAsync(request, layout, projects, cancellation)
                .ConfigureAwait(false);
            if (built.IsFailed(out var unbuilt, out var baseline))
            {
                return unbuilt;
            }

            var selected = SelectMembers(layout, baseline, members);
            var original = selected.Any(selection => !selection.IsFailed(out _, out _))
                ? await RunOriginalAsync(request, layout, baseline.Launch, cancellation)
                    .ConfigureAwait(false)
                : null;
            opened = new ReferenceCohort(
                workspaces,
                request,
                layout,
                projects,
                baseline,
                selected,
                original
            );
            return Result.Succeeded(opened);
        }
        finally
        {
            if (opened is null)
            {
                workspaces.Remove(layout);
            }
        }
    }

    /// <summary>候補群が共有する作業領域での元の build の全テストの実行と、判定の基準としての検証</summary>
    /// <param name="request">共有する元の build とテストの入力</param>
    /// <param name="layout">候補群が所有する作業領域の配置</param>
    /// <param name="launch">元の build のテストの起動の特定</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>元の全テストの実行と、基準に使えない理由、元の名簿への対応</returns>
    private async Task<CohortOriginal> RunOriginalAsync(
        ReferenceRequest request,
        ReferenceLayout layout,
        NativeTestLaunch launch,
        CancellationToken cancellation
    )
    {
        var run = await RunSettledAsync(request, layout, launch, "baseline", null, cancellation)
            .ConfigureAwait(false);
        var problem = BaselineProblem(
            tests,
            request.ObservedTests,
            launch,
            run,
            null,
            out var positions
        );
        return new CohortOriginal(run, problem, positions);
    }

    /// <summary>候補群の一件の変異の判定と書き出し</summary>
    /// <remarks>
    /// 元の build を済ませた作業領域の文書の file と SHA-256 を確かめて編集を当て、元の build の binlog を対照に増分の SDK の build をし、文書を原本の内容に書き戻してから新規 process でテストする。
    /// 基準は候補群の元の build と元のテストの実行で、変異の間で source の編集・テストの状態・判定を引き継がない。
    /// bin と obj は引き継ぐが、書き戻した文書の更新時刻が進むので次の build はそれを compile し直す。
    /// テストの実行が作業領域に残した file は消し、既存の file を書き換えていれば作業領域を原本から写し直す
    /// </remarks>
    /// <param name="cohort">開いた候補群</param>
    /// <param name="index">候補群での位置</param>
    /// <param name="member">その位置の一件</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>判定か、この変異だけの選択の失敗</returns>
    internal async Task<Result<ReferenceOutcome.Judged, ReferenceFailure>> JudgeInCohortAsync(
        ReferenceCohort cohort,
        int index,
        CohortMember member,
        CancellationToken cancellation
    )
    {
        if (cohort.Selected[index].IsFailed(out var unselected, out var mutant))
        {
            return unselected;
        }

        var original =
            cohort.Original
            ?? throw new InvalidOperationException(
                "選べた候補があるのに元のテストを実行していない"
            );
        var judgement = cohort.Trial(member, mutant);
        var result = original.Problem is { } problem
            ? judgement.Recorded(original.Run, null, null, problem)
            : await MutateAsync(
                    judgement,
                    original.Run,
                    null,
                    _ => { },
                    incremental: true,
                    cancellation
                )
                .ConfigureAwait(false);
        return Result.Succeeded(
            new ReferenceOutcome.Judged(result, reports.WriteResult(member.Output, result))
            {
                RosterPositions = original.RosterPositions,
            }
        );
    }
}
