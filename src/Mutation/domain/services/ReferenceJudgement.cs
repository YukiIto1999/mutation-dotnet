using System.Globalization;

namespace Mutation.Domain;

/// <summary>元の build と単体変異の build の、新規 process での実行結果の突き合わせ</summary>
/// <remarks>
/// 検出の根拠は元で成功したテストの失敗。元にないテストが加わった実行は対象外
/// 未検出は、元のテストが全て成功し、変異でも同じ識別子の同じテストが全て成功して正常に終わったときだけ確定する。
/// それ以外(元の失敗、識別子の欠落や追加、異常な終了、期限切れ、取り消し)は理由付きで未判定にする
/// </remarks>
public static class ReferenceJudgement
{
    /// <summary>名前を並べるときの上限</summary>
    private const int NamesShown = 10;

    /// <summary>元の実行が判定の基準に使えない理由。使えるなら不在</summary>
    /// <param name="baseline">元の build の実行</param>
    /// <param name="expected">テスト識別子を指定した実行で、記録されるべき識別子の集合。全件の実行なら不在</param>
    /// <returns>未判定の理由か不在</returns>
    public static ReferenceVerdict.Unjudged? BaselineProblem(NativeTestRun baseline, IReadOnlyCollection<string>? expected)
    {
        if (Interrupted(baseline, "baseline") is { } interrupted)
        {
            return interrupted;
        }

        var failed = baseline.Results.Any(r => r.Outcome == NativeTestOutcome.Failed);
        var exitedPassing = baseline.Completion is NativeTestCompletion.Passed;
        if (exitedPassing == failed)
        {
            return Unjudged("baseline-inconsistent", $"終了コード {baseline.ExitCode} とテストの失敗の記録が食い違う");
        }

        if (failed)
        {
            return Unjudged("baseline-failures", Names([.. baseline.Results.Where(result => result.Outcome == NativeTestOutcome.Failed)]));
        }

        if (baseline.Results.Count == 0 || baseline.Results.All(r => r.Outcome != NativeTestOutcome.Passed))
        {
            return Unjudged("baseline-no-passing-test", "元の build で成功したテストが記録されていない");
        }

        var abnormal = baseline.Results.Where(r => r.Outcome != NativeTestOutcome.Passed).ToArray();
        if (abnormal.Length > 0)
        {
            return Unjudged("baseline-abnormal-outcome", Names(abnormal));
        }

        return expected is not null && !Records(baseline, expected)
            ? Unjudged("uid-selection-mismatch", "元の実行が記録したテストが指定した識別子と一致しない")
            : null;
    }

    /// <summary>元と変異の実行からの判定</summary>
    /// <param name="baseline">元の build の実行</param>
    /// <param name="mutant">変異の build の実行</param>
    /// <param name="expected">テスト識別子を指定した実行で、記録されるべき識別子の集合。全件の実行なら不在</param>
    /// <returns>判定</returns>
    public static ReferenceVerdict Judge(NativeTestRun baseline, NativeTestRun mutant, IReadOnlyCollection<string>? expected)
    {
        if (BaselineProblem(baseline, expected) is { } problem)
        {
            return problem;
        }

        if (Interrupted(mutant, "mutant") is { } interrupted)
        {
            return interrupted;
        }

        if (expected is not null && !Records(mutant, expected))
        {
            return Unjudged("uid-selection-mismatch", "変異の実行が記録したテストが指定した識別子と一致しない");
        }

        if (mutant.Results.Any(r => r.Outcome == NativeTestOutcome.Abnormal))
        {
            return Unjudged("mutant-abnormal-outcome", "変異のテストの記録に中断や異常終了がある");
        }

        var before = baseline.Results.ToDictionary(r => r.TestId, StringComparer.Ordinal);
        if (mutant.Completion is not NativeTestCompletion.TestsFailed)
        {
            return Survival(mutant, before);
        }

        List<NativeTestResult>? killers = null;
        foreach (var result in mutant.Results)
        {
            if (!before.ContainsKey(result.TestId))
            {
                return Unjudged("roster-mismatch", $"元の実行にないテスト: {result.Name} [{result.TestId}]");
            }
            if (result.Outcome == NativeTestOutcome.Failed)
            {
                (killers ??= []).Add(result);
            }
        }
        return killers is not null
            ? new ReferenceVerdict.Killed(killers)
            : Unjudged("failure-not-attributable", "変異で失敗したテストが元の build で成功したテストに無い");
    }

    /// <summary>正常に終わった変異の実行の、未検出の確定か未判定</summary>
    private static ReferenceVerdict Survival(
        NativeTestRun mutant,
        Dictionary<string, NativeTestResult> before
    )
    {
        if (mutant.Results.Any(r => r.Outcome == NativeTestOutcome.Failed))
        {
            return Unjudged("mutant-inconsistent", $"終了コード {mutant.ExitCode} とテストの失敗の記録が食い違う");
        }

        var after = mutant.Results.ToDictionary(r => r.TestId, StringComparer.Ordinal);
        var missing = before.Values.Where(r => !after.ContainsKey(r.TestId)).ToArray();
        var added = after.Values.Where(r => !before.ContainsKey(r.TestId)).ToArray();
        if (missing.Length > 0 || added.Length > 0)
        {
            return Unjudged("roster-mismatch", $"欠けたテスト: {Names(missing)} / 増えたテスト: {Names(added)}");
        }

        var changed = after.Values.Where(r => before[r.TestId].Outcome != r.Outcome).ToArray();
        return changed.Length > 0
            ? Unjudged("outcome-changed", $"結末が元と変わったテスト: {Names(changed)}")
            : new ReferenceVerdict.Survived(after.Values.Count(r => r.Outcome == NativeTestOutcome.Passed));
    }

    /// <summary>止めたか異常に終わった実行と、識別子が重複した記録の未判定。正常に終わっていれば不在</summary>
    private static ReferenceVerdict.Unjudged? Interrupted(NativeTestRun run, string phase) =>
        run.Completion switch
        {
            NativeTestCompletion.Abnormal abnormal => Unjudged($"{phase}-abnormal", abnormal.Detail),
            NativeTestCompletion.TimedOut timedOut => Unjudged(
                $"{phase}-timeout",
                string.Create(CultureInfo.InvariantCulture, $"{timedOut.Seconds} 秒の期限を超えて止めた")
            ),
            NativeTestCompletion.Cancelled => Unjudged("cancelled", "取り消しを受けて止めた"),
            NativeTestCompletion.Passed or NativeTestCompletion.TestsFailed
                when run.Results.DistinctBy(r => r.TestId, StringComparer.Ordinal).Count() != run.Results.Count =>
                Unjudged($"{phase}-duplicate-test-id", "同じ識別子のテストが複数記録された"),
            NativeTestCompletion.Passed => null,
            NativeTestCompletion.TestsFailed => null,
        };

    /// <summary>記録した識別子の集合が指定と一致するか</summary>
    private static bool Records(NativeTestRun run, IReadOnlyCollection<string> expected) =>
        run.Results.Count == expected.Count && run.Results.All(r => expected.Contains(r.TestId));

    /// <summary>テストの名前の先頭からの列挙</summary>
    private static string Names(NativeTestResult[] results)
    {
        if (results.Length == 0)
        {
            return "なし";
        }

        var shown = string.Join(", ", results.Take(NamesShown).Select(r => $"{r.Name} [{r.TestId}]"));
        return results.Length > NamesShown ? $"{shown} ほか {results.Length - NamesShown} 件" : shown;
    }

    /// <summary>未判定の組み立て</summary>
    private static ReferenceVerdict.Unjudged Unjudged(string reason, string detail) => new(reason, detail);
}
