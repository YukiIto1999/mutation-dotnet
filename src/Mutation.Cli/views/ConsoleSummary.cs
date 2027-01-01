using System.Globalization;
using System.Text;
using Mutation.Domain;

namespace Mutation.Cli;

/// <summary>実行結果の要約文の組み立て</summary>
public static class ConsoleSummary
{
    /// <summary>対象ごとの帰結と状態別件数と検出率と段階別時間を一枚に集約する処理</summary>
    /// <param name="result">実行全体の確定結果</param>
    /// <returns>端末へ出す複数行の要約</returns>
    public static string Render(MutationRunResult result)
    {
        var builder = new StringBuilder();
        AppendTargets(builder, result);
        AppendStatusCounts(builder, result);
        AppendUnjudgedReasons(builder, result);
        builder.AppendLine(CultureInfo.InvariantCulture, $"mutation score {Percent(result.Score)}");
        var t = result.Timings;
        builder.AppendLine(
            CultureInfo.InvariantCulture,
            $"build {t.BuildMs:F0}ms / mutate {t.MutateMs:F0}ms / compile {t.CompileMs:F0}ms"
                + $" / baseline {t.BaselineMs:F0}ms / testing {t.TestingMs:F0}ms / total {t.TotalMs:F0}ms"
        );
        return builder.ToString();
    }

    /// <summary>対象ごとの帰結の行と `--since` で選別した対象の選別の行</summary>
    private static void AppendTargets(StringBuilder builder, MutationRunResult result)
    {
        foreach (var outcome in result.Outcomes)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"{Describe(outcome)}");
        }

        foreach (var target in result.Completed.Where(target => target.Selection is not null))
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"選別 {target.Name}: {Selection(target.Selection!)}"
            );
        }
    }

    /// <summary>判定の状態を名前ごとに数えた件数の行(名前の序数順)</summary>
    private static void AppendStatusCounts(StringBuilder builder, MutationRunResult result)
    {
        var byStatus = result
            .Completed.SelectMany(t => t.Verdicts.Values)
            .GroupBy(VerdictNames.For)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var group in byStatus)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"{group.Key, -13} {group.Count(), 6}"
            );
        }
    }

    /// <summary>
    /// 判定がそろわなかった理由の行
    /// 判定がそろわなかった理由は中断・入力の置き換え・判定に至らなかった対象・test runner の失敗
    /// </summary>
    private static void AppendUnjudgedReasons(StringBuilder builder, MutationRunResult result)
    {
        if (result.IsInterrupted || result.UnjudgedCount > 0)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"走行 {result.State}: 判定を確定できなかった変異 {result.UnjudgedCount} 件を Pending と報告し、score の母数に入れていない"
            );
        }

        var replaced = result
            .Completed.SelectMany(target => target.Verdicts.Values.OfType<MutantVerdict.Unjudged>())
            .Select(verdict => verdict.Cause)
            .OfType<UnjudgedCause.InputsChanged>()
            .ToList();
        if (replaced.Count > 0)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"走行の間に入力の内容が置き換わり、それより後の変異 {replaced.Count} 件を判定していない: {FailureLines.Listed([.. replaced.SelectMany(cause => cause.Paths).Distinct(StringComparer.Ordinal)])}。入力の変更を終えてから `run` をやり直す"
            );
        }

        if (result.FailedTargets.Any())
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"走行 {result.State}: 判定に至らなかった対象 {string.Join(", ", result.FailedTargets.Select(failure => failure.Name))} がある。完了した走行として扱えない"
            );
        }

        if (result.RunnerFailureCount > 0)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"test runner の失敗で判定できなかった変異 {result.RunnerFailureCount} 件がある。検出に数えておらず、テストが変異を検出した結果ではない"
            );
        }
    }

    /// <summary>対象一件の帰結の一行</summary>
    private static string Describe(TargetOutcome outcome) =>
        outcome switch
        {
            TargetOutcome.Completed { Result.Empty: { } empty } completed => string.Create(
                CultureInfo.InvariantCulture,
                $"{completed.Result.Name, -40} {(completed.Result.Unbuilt is null ? "変異なし" : "build せず")}  {empty.Name}: {Empty(empty)}"
            ),
            TargetOutcome.Completed completed => string.Create(
                CultureInfo.InvariantCulture,
                $"{completed.Result.Name, -40} 変異 {completed.Result.Mutants.Count, 6}  score {Percent(Score(completed.Result))}"
            ),
            TargetOutcome.Failed failed => string.Create(
                CultureInfo.InvariantCulture,
                $"{failed.Name, -40} 中断  {FailureLines.Describe(failed.Failure)}"
            ),
        };

    /// <summary>対象が変異を一件も持たない理由の説明</summary>
    private static string Empty(EmptyReason reason) =>
        reason switch
        {
            EmptyReason.NotBuilt { Reason: UnbuiltReason.NoChangedSource } =>
                "変更行の部分集合で、対象の Compile item にも置き場の下の .cs にも変更がない",
            EmptyReason.NotBuilt { Reason: UnbuiltReason.OutsideMutateScope } =>
                "対象の Compile item がどれも --mutate の範囲に入らない（glob は対象の project の directory から見た path と比べる）",
            EmptyReason.NoImpact => "基点からの変更が対象の入力に届かない",
            EmptyReason.NoMutantOnChangedLines => "変異できる箇所が変更行に重ならない",
            EmptyReason.NoMutableCode => "指定した範囲に変異できる箇所がない",
        };

    /// <summary>`--since` の実行で対象の変異候補を選んだ範囲と理由の一行</summary>
    private static string Selection(CandidateSelection selection) =>
        selection.Scope switch
        {
            SelectionScope.NoImpact => "no-impact: 変更がなく、候補は空",
            SelectionScope.FullProduction =>
                $"full-production: {Relations(selection.Reasons)} が対象へ届き、届く先を file より細かく選べないため、対象の全範囲を候補にした",
            SelectionScope.ExplicitSubset =>
                $"changed-lines: 変更行に重なる変異だけの明示した部分集合で、影響する範囲の分析ではない。未分析: {Relations(selection.Unanalysed)}",
        };

    /// <summary>変更した file が対象へ届く関係と件数の列挙(なければ「なし」)</summary>
    private static string Relations(IReadOnlyList<ImpactReason> reasons) =>
        reasons.Count == 0
            ? "なし"
            : string.Join(
                ", ",
                reasons.Select(reason => $"{reason.Relation.Name} {reason.Paths.Count} 件")
            );

    /// <summary>対象一件の検出率(検出も非検出もなければ不在)</summary>
    private static double? Score(TargetResult target) =>
        target.DetectedCount + target.UndetectedCount == 0
            ? null
            : (double)target.DetectedCount / (target.DetectedCount + target.UndetectedCount);

    /// <summary>検出率の百分率表記(不在なら横棒)</summary>
    private static string Percent(double? score) =>
        score is { } value ? value.ToString("P2", CultureInfo.InvariantCulture) : "-";
}
