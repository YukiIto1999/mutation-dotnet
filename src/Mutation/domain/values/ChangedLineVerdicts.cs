namespace Mutation.Domain;

/// <summary>変わった行に重なる変異の確定結果(変更ごとの検査の合否の材料)</summary>
/// <param name="OnChangedLines">変わった行と範囲が一行でも重なる変異(報告に並んだ順)</param>
/// <param name="Unanalysed">
/// 変更行の選別が未分析として残した影響の関係と件数
/// この判定ではこれらの関係と件数を除外
/// </param>
public sealed record ChangedLineVerdicts(
    IReadOnlyList<RecordedMutant> OnChangedLines,
    IReadOnlyList<string> Unanalysed
)
{
    /// <summary>テストが検出しなかった変異(生存と被覆なし)</summary>
    public IReadOnlyList<RecordedMutant> Undetected { get; } =
    [.. OnChangedLines.Where(mutant => mutant.Verdict.IsUndetected)];

    /// <summary>
    /// 判定を確定できなかった変異
    /// 未検出と数えず合否を決められない材料として別に持つ変異
    /// </summary>
    public IReadOnlyList<RecordedMutant> Unjudged { get; } =
    [.. OnChangedLines.Where(mutant => mutant.Verdict is MutantVerdict.Unjudged)];

    /// <summary>報告の変異から変わった行に重なるものだけの選別</summary>
    /// <remarks>変わった行の外にある変異は確定結果によらず合否の対象外</remarks>
    /// <param name="mutants">報告に記録された全変異</param>
    /// <param name="changes">差分の基点から変わった行</param>
    /// <param name="unanalysed">報告が未分析として残した影響の関係と件数(なければ空)</param>
    /// <returns>変わった行に重なる変異の確定結果</returns>
    public static ChangedLineVerdicts Select(
        IEnumerable<RecordedMutant> mutants,
        ChangedLines changes,
        IReadOnlyList<string>? unanalysed = null
    ) =>
        new(
            [
                .. mutants.Where(mutant =>
                    changes.Overlaps(mutant.FilePath, mutant.Span.Line, mutant.Span.EndLine)
                ),
            ],
            unanalysed ?? []
        );
}
