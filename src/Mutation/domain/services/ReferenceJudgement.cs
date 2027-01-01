using System.Globalization;

namespace Mutation.Domain;

/// <summary>元の build と単体変異の build を新規 process で実行した結果の突き合わせ</summary>
/// <remarks>
/// 検出の根拠は元のテストが全て成功し変異の下で実行したテストの一件以上が失敗したこと
/// 未検出が確定するのは変異の下で実行したテストが全て成功して正常に終わったときだけ
/// data source の列挙を通る変異によるテストの識別子の変更かテストの増減
/// 名簿の変化そのものは検出に数えず変異後の名簿の結末で判定
/// それ以外(元の失敗・テストの無い実行・成功でも失敗でもない結末・異常な終了・期限と常駐メモリの上限の超過・取り消し)は理由付きで未判定
/// </remarks>
public static class ReferenceJudgement
{
    /// <summary>名前を並べるときの上限</summary>
    private const int NamesShown = 10;

    /// <summary>元の実行が判定の基準に使えない理由(使えるなら不在)</summary>
    /// <param name="baseline">元の build の実行</param>
    /// <param name="expected">テスト識別子を指定した実行で記録されるべき識別子の集合(全件の実行なら不在)</param>
    /// <returns>未判定の理由か不在</returns>
    public static ReferenceVerdict.Unjudged? BaselineProblem(
        NativeTestRun baseline,
        IReadOnlySet<string>? expected
    )
    {
        if (Interrupted(baseline, "baseline") is { } interrupted)
        {
            return interrupted;
        }

        var failed = baseline.Results.Any(r => r.Outcome == NativeTestOutcome.Failed);
        var exitedPassing = baseline.Completion is NativeTestCompletion.Passed;
        if (exitedPassing == failed)
        {
            return Unjudged(
                "baseline-inconsistent",
                $"終了コード {baseline.ExitCode} とテストの失敗の記録が食い違う"
            );
        }

        if (failed)
        {
            return Unjudged(
                "baseline-failures",
                Names([
                    .. baseline.Results.Where(result => result.Outcome == NativeTestOutcome.Failed),
                ])
            );
        }

        if (
            baseline.Results.Count == 0
            || baseline.Results.All(r => r.Outcome != NativeTestOutcome.Passed)
        )
        {
            return Unjudged(
                "baseline-no-passing-test",
                "元の build で成功したテストが記録されていない"
            );
        }

        var abnormal = baseline.Results.Where(r => r.Outcome != NativeTestOutcome.Passed).ToArray();
        if (abnormal.Length > 0)
        {
            return Unjudged("baseline-abnormal-outcome", Names(abnormal));
        }

        return expected is not null && !Records(baseline, expected)
            ? Unjudged(
                "uid-selection-mismatch",
                "元の実行が記録したテストが指定した識別子と一致しない"
            )
            : null;
    }

    /// <summary>元と変異の実行からの判定</summary>
    /// <param name="baseline">元の build の実行</param>
    /// <param name="mutant">変異の build の実行</param>
    /// <param name="expected">テスト識別子を指定した実行で記録されるべき識別子の集合(全件の実行なら不在)</param>
    /// <returns>判定</returns>
    public static ReferenceVerdict Judge(
        NativeTestRun baseline,
        NativeTestRun mutant,
        IReadOnlySet<string>? expected
    )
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
            return Unjudged(
                "uid-selection-mismatch",
                "変異の実行が記録したテストが指定した識別子と一致しない"
            );
        }

        if (mutant.Results.Any(r => r.Outcome == NativeTestOutcome.Abnormal))
        {
            return Unjudged("mutant-abnormal-outcome", "変異のテストの記録に中断や異常終了がある");
        }

        var failed = mutant.Results.Where(r => r.Outcome == NativeTestOutcome.Failed).ToArray();
        if (mutant.Completion is not NativeTestCompletion.TestsFailed)
        {
            return failed.Length > 0
                ? Unjudged(
                    "mutant-inconsistent",
                    $"終了コード {mutant.ExitCode} とテストの失敗の記録が食い違う"
                )
                : Survival(mutant);
        }

        return failed.Length > 0
            ? new ReferenceVerdict.Killed(Witnesses(baseline, mutant, failed))
            : Unjudged(
                "failure-not-attributable",
                "変異の実行は失敗で終わったが、失敗したテストの記録が無い"
            );
    }

    /// <summary>失敗の無い変異の実行に対する未検出の確定か未判定</summary>
    private static ReferenceVerdict Survival(NativeTestRun mutant)
    {
        if (mutant.Results.Count == 0)
        {
            return Unjudged("mutant-no-test", "変異の下で実行されたテストが無い");
        }

        var changed = mutant.Results.Where(r => r.Outcome != NativeTestOutcome.Passed).ToArray();
        return changed.Length > 0
            ? Unjudged("outcome-changed", $"結末が元と変わったテスト: {Names(changed)}")
            : new ReferenceVerdict.Survived(mutant.Results.Count);
    }

    /// <summary>失敗した変異の実行で検出したテストとして記すテスト</summary>
    /// <param name="baseline">元の build の実行</param>
    /// <param name="mutant">変異の build の実行</param>
    /// <param name="failed">変異の下で失敗したテスト</param>
    /// <returns>
    /// 失敗したテストのうち元の名簿にあるもの
    /// 無ければ元の名簿から消えた最初のテスト(それも無ければ失敗したテスト)
    /// </returns>
    private static NativeTestResult[] Witnesses(
        NativeTestRun baseline,
        NativeTestRun mutant,
        NativeTestResult[] failed
    )
    {
        var before = baseline.Results.Select(r => r.TestId).ToHashSet(StringComparer.Ordinal);
        var known = failed.Where(r => before.Contains(r.TestId)).ToArray();
        if (known.Length > 0)
        {
            return known;
        }

        var after = mutant.Results.Select(r => r.TestId).ToHashSet(StringComparer.Ordinal);
        return baseline.Results.FirstOrDefault(r => !after.Contains(r.TestId)) is { } vanished
            ? [vanished]
            : failed;
    }

    /// <summary>止めたか異常に終わった実行・識別子が重複した記録に対する未判定(正常に終わっていれば不在)</summary>
    private static ReferenceVerdict.Unjudged? Interrupted(NativeTestRun run, string phase) =>
        run.Completion switch
        {
            NativeTestCompletion.Abnormal abnormal => Unjudged(
                $"{phase}-abnormal",
                abnormal.Detail
            ),
            NativeTestCompletion.TimedOut timedOut => Unjudged(
                $"{phase}-timeout",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{timedOut.Seconds} 秒の期限を超えて止めた"
                )
            ),
            NativeTestCompletion.MemoryExceeded exceeded => Unjudged(
                $"{phase}-memory",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"常駐メモリの上限 {exceeded.LimitBytes >> 20} MiB を超えて止めた"
                )
            ),
            NativeTestCompletion.Cancelled => Unjudged("cancelled", "取り消しを受けて止めた"),
            NativeTestCompletion.Passed
            or NativeTestCompletion.TestsFailed
                when run.Results.DistinctBy(r => r.TestId, StringComparer.Ordinal).Count()
                    != run.Results.Count => Unjudged(
                $"{phase}-duplicate-test-id",
                "同じ識別子のテストが複数記録された"
            ),
            NativeTestCompletion.Passed => null,
            NativeTestCompletion.TestsFailed => null,
        };

    /// <summary>記録した識別子の集合が指定と一致するか</summary>
    private static bool Records(NativeTestRun run, IReadOnlySet<string> expected) =>
        run.Results.Count == expected.Count && run.Results.All(r => expected.Contains(r.TestId));

    /// <summary>テストの名前の先頭からの列挙</summary>
    private static string Names(NativeTestResult[] results)
    {
        var shown = string.Join(
            ", ",
            results.Take(NamesShown).Select(r => $"{r.Name} [{r.TestId}]")
        );
        return results.Length > NamesShown
            ? $"{shown} ほか {results.Length - NamesShown} 件"
            : shown;
    }

    /// <summary>未判定の組み立て</summary>
    private static ReferenceVerdict.Unjudged Unjudged(string reason, string detail) =>
        new(reason, detail);
}
