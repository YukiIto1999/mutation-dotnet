using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>単体ソース候補群が共有する、原本の複写、元の build、候補の選択、元の全テストの実行、compiler の分岐</summary>
    /// <remarks>
    /// 集約走行専用。単独の reference は変異ごとに元の build と元のテストをやり直す <see cref="ExecuteAsync"/> を使う。
    /// 候補の一覧は元の build の compile から、選んだ文書と演算子の和について一度だけ列挙し、
    /// 各変異の文書と演算子に絞ってから鍵の一意な一致を求める。元のテストは選べた候補があるときだけ全件を一度実行する。
    /// 元のテストの後、選べた全ての変異について元の build の csc を分岐させる。
    /// 失敗した場合は作業 directory を消し、どの変異の判定も作らない
    /// </remarks>
    /// <param name="request">共有する元の build とテストの入力。鍵もテスト識別子も持たない</param>
    /// <param name="members">変異ごとの入力。鍵、元の文書、演算子を持ち、対象・root・作業 directory・期限が request と同じで、テスト識別子を持たない</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>破棄で作業 directory を消す候補群か、元の build を共有できない失敗</returns>
    /// <exception cref="ArgumentException">変異が無いか、共有できない入力の組を渡したときに送出</exception>
    internal async Task<Result<ReferenceCohort, ReferenceFailure>> OpenCohortAsync(
        ReferenceRequest request,
        IReadOnlyList<ReferenceRequest> members,
        CancellationToken cancellation
    )
    {
        if (request.MutantKey is not null || request.TestUids.Count > 0 || members.Count == 0 || !members.All(member => Joins(request, member)))
        {
            throw new ArgumentException("候補群は鍵の無い共有の入力と、同じ対象・root・期限で文書と演算子を絞った一件以上の変異で作る", nameof(members));
        }

        var prepared = workspaces.Prepare(
            request.Roots,
            request.Scratch,
            request.CopiedProjects,
            request.OmittedIgnored
        );
        if (prepared.IsFailed(out var failed, out var layout))
        {
            return failed;
        }

        ReferenceCohort? opened = null;
        try
        {
            var projects = InWorkspace(request.Projects, layout);
            var built = await BuildOriginalAsync(request, layout, projects, cancellation).ConfigureAwait(false);
            if (built.IsFailed(out var unbuilt, out var baseline))
            {
                return unbuilt;
            }

            var selected = SelectMembers(layout, baseline, members);
            var original = selected.Any(selection => !selection.IsFailed(out _, out _))
                ? await RunTestsAsync(request, baseline.Launch, "baseline", cancellation).ConfigureAwait(false)
                : null;
            IReadOnlyDictionary<string, int>? positions = null;
            var problem = original is null ? null : BaselineProblem(tests, request.ObservedTests, baseline.Launch, original, null, out positions);
            var branches = original is null || problem is not null
                ? []
                : await BranchAsync(layout, baseline, selected, request.Timeout, cancellation).ConfigureAwait(false);
            var cohort = new ReferenceCohort(workspaces, request, layout, projects, baseline, members, selected, original)
            {
                OriginalProblem = problem, RosterPositions = positions, Branches = branches,
            };
            opened = cohort;
            return Result.Succeeded(cohort);
        }
        finally
        {
            if (opened is null && !request.KeepWorkspace)
            {
                workspaces.Remove(layout);
            }
        }
    }

    /// <summary>候補群の一件の変異の判定と書き出し</summary>
    /// <remarks>
    /// compiler の分岐が拒否した変異は、その拒否を compile の失敗とする。
    /// それ以外は作業領域を原本から同じ絶対 path へ写し直し、文書の file と SHA-256 を確かめて編集を当て、元の build の binlog を対照に通常の SDK の build をし、新規 process でテストする。
    /// 基準は候補群の元の build と元のテストの実行で、変異の間で bin・obj・テストの状態・判定を引き継がない
    /// </remarks>
    /// <param name="cohort">開いた候補群</param>
    /// <param name="index">候補群の変異の位置</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>判定か、この変異だけの選択の失敗</returns>
    internal async Task<Result<ReferenceOutcome, ReferenceFailure>> JudgeInCohortAsync(
        ReferenceCohort cohort,
        int index,
        CancellationToken cancellation
    )
    {
        if (cohort.Selected[index].IsFailed(out var unselected, out var mutant))
        {
            return unselected;
        }

        var baseline = cohort.Tests ?? throw new InvalidOperationException("選べた候補があるのに元のテストを実行していない");
        var judgement = new ReferenceTrial(
            cohort.Members[index],
            cohort.Layout,
            cohort.Projects,
            mutant,
            cohort.Build.Launch,
            cohort.Build.BinlogPath
        );
        ReferenceResult result;
        if (cohort.OriginalProblem is { } problem)
        {
            result = judgement.Recorded(baseline, null, null, problem);
        }
        else if (cohort.Branches.ElementAtOrDefault(index) is CompilerBranch.Rejected rejected)
        {
            var failure = new ReferenceFailure(IReferenceBuilds.BranchStage, rejected.Detail);
            result = judgement.Recorded(baseline, null, failure, new ReferenceVerdict.CompileError(rejected.Detail));
        }
        else
        {
            result = await MutateAsync(judgement, baseline, null, _ => { }, cancellation).ConfigureAwait(false);
        }

        result = result with { Branch = cohort.Branches.ElementAtOrDefault(index) };
        var path = reports.WriteResult(judgement.Request.Output, result);
        return Result.Succeeded<ReferenceOutcome>(new ReferenceOutcome.Judged(result.Verdict, path) { Observation = result, RosterPositions = cohort.RosterPositions });
    }

    /// <summary>変異の入力が共有の入力と同じ対象・root・作業 directory・期限で、文書と演算子を絞った単体の選択か</summary>
    private static bool Joins(ReferenceRequest request, ReferenceRequest member) =>
        member is { MutantKey: not null, SelectedDocument: not null, Operators.Count: 1, TestUids.Count: 0 }
        && member.Projects == request.Projects
        && member.Roots.SequenceEqual(request.Roots, StringComparer.Ordinal)
        && member.ReferencedProjects.SequenceEqual(request.ReferencedProjects, StringComparer.Ordinal)
        && member.Scratch == request.Scratch
        && member.OmittedIgnored.Patterns.SequenceEqual(request.OmittedIgnored.Patterns, StringComparer.Ordinal)
        && member.Timeout == request.Timeout;

    /// <summary>元の build の compile から、選んだ文書と演算子の和について一度だけ列挙した候補による各変異の選択</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="baseline">元の build の成果</param>
    /// <param name="members">変異ごとの入力</param>
    /// <returns>members と同じ順の、選んだ候補か、その変異だけの選択の失敗</returns>
    private Result<ReferenceMutant, ReferenceFailure>[] SelectMembers(
        ReferenceLayout layout,
        ReferenceBuild baseline,
        IReadOnlyList<ReferenceRequest> members
    )
    {
        var copied = members.Select(member => CopiedDocument(layout, member.SelectedDocument!)).ToArray();
        var documents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in copied)
        {
            if (!document.IsFailed(out _, out var path))
            {
                documents.Add(path);
            }
        }

        var operators = members.SelectMany(member => member.Operators!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        IReadOnlyList<ReferenceMutant> candidates = documents.Count == 0 ? [] : mutants.Enumerate(baseline.Sut, documents, operators);
        var keyed = new Dictionary<string, ReferenceMutant?>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (candidate.Key is { } key && !keyed.TryAdd(key, candidate))
            {
                keyed[key] = null;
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

            selected[i] = keyed.GetValueOrDefault(member.MutantKey!) is { } mutant
                && mutant.DocumentPath == path
                && StringComparer.OrdinalIgnoreCase.Equals(member.Operators![0], mutant.OperatorName)
                ? Result.Succeeded(mutant)
                : Result.Failed(new ReferenceFailure("select", $"鍵 {member.MutantKey} の候補が現在の source で一意に決まらない"));
        }

        return selected;
    }

    /// <summary>集約走行で選ばれた文書の作業領域での絶対 path</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="document">元の文書の絶対 path</param>
    /// <returns>写した通常の file の作業領域での path か、複写していない選択の失敗</returns>
    private static Result<string, ReferenceFailure> CopiedDocument(ReferenceLayout layout, string document)
    {
        var relative = Path.GetRelativePath(layout.Base, document);
        return layout.Files.Contains(relative, StringComparer.Ordinal)
            ? Result.Succeeded(layout.ToWorkspace(document))
            : Result.Failed(new ReferenceFailure("select", $"単体変異の文書を作業領域に複写できていない: {relative}"));
    }
}
