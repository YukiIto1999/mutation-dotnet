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
            CohortOriginal? original = null;
            if (selected.Any(selection => !selection.IsFailed(out _, out _)))
            {
                var run = await RunSettledAsync(
                        request,
                        layout,
                        baseline.Launch,
                        "baseline",
                        null,
                        cancellation
                    )
                    .ConfigureAwait(false);
                var problem = BaselineProblem(
                    tests,
                    request.ObservedTests,
                    baseline.Launch,
                    run,
                    null,
                    out var positions
                );
                original = new CohortOriginal(run, problem, positions);
            }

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

    /// <summary>元の build の compile から、選んだ文書と演算子の和について一度だけ列挙した候補による各変異の選択</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="baseline">元の build の成果</param>
    /// <param name="members">候補群</param>
    /// <returns>members と同じ順の、選んだ候補か、その変異だけの選択の失敗</returns>
    private Result<ReferenceMutant, ReferenceFailure>[] SelectMembers(
        ReferenceLayout layout,
        ReferenceBuild baseline,
        IReadOnlyList<CohortMember> members
    )
    {
        var copied = members.Select(member => CopiedDocument(layout, member.Document)).ToArray();
        var documents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in copied)
        {
            if (!document.IsFailed(out _, out var path))
            {
                documents.Add(path);
            }
        }

        var operators = members
            .Select(member => member.OperatorName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        IReadOnlyList<ReferenceMutant> candidates =
            documents.Count == 0 ? [] : mutants.Enumerate(baseline.Sut, documents, operators);
        var keyed = new Dictionary<string, ReferenceMutant>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (candidate.Key is { } key)
            {
                keyed.TryAdd(key, candidate);
            }
        }

        var selected = new Result<ReferenceMutant, ReferenceFailure>[members.Count];
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (copied[i].IsFailed(out var uncopied, out var path))
            {
                selected[i] = uncopied;
                continue;
            }

            selected[i] =
                keyed.GetValueOrDefault(member.Key) is { } mutant
                && mutant.DocumentPath == path
                && StringComparer.OrdinalIgnoreCase.Equals(member.OperatorName, mutant.OperatorName)
                    ? Result.Succeeded(mutant)
                    : Result.Failed(
                        new ReferenceFailure(
                            "select",
                            $"鍵 {member.Key} の候補が現在の source に無い"
                        )
                    );
        }

        return selected;
    }

    /// <summary>集約走行で選ばれた文書の作業領域での絶対 path</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="document">元の文書の絶対 path</param>
    /// <returns>写した通常の file の作業領域での path か、複写していない選択の失敗</returns>
    private static Result<string, ReferenceFailure> CopiedDocument(
        ReferenceLayout layout,
        string document
    )
    {
        var relative = Path.GetRelativePath(layout.Base, document);
        return layout.Files.Contains(relative, StringComparer.Ordinal)
            ? Result.Succeeded(layout.ToWorkspace(document))
            : Result.Failed(
                new ReferenceFailure(
                    "select",
                    $"単体変異の文書を作業領域に複写できていない: {relative}"
                )
            );
    }
}
