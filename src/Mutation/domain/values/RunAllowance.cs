namespace Mutation.Domain;

/// <summary>新規 process の一実行に許す資源</summary>
/// <param name="BudgetMs">run の実行時間予算</param>
/// <param name="MemoryBytes">常駐メモリの上限。課さなければ不在</param>
public readonly record struct RunAllowance(double BudgetMs, long? MemoryBytes)
{
    /// <summary>今の機で測った対照からの、同じテスト列か、その一部を変異の下で走らせ直す資源。この資源より少なくしない</summary>
    /// <param name="controlMs">変異のない対照の所要時間</param>
    /// <param name="controlPeakBytes">変異のない対照の常駐メモリの最大。測れなければ不在</param>
    /// <returns>再実行に許す資源</returns>
    public RunAllowance Remeasured(double controlMs, long? controlPeakBytes) =>
        new(
            TimeoutJudgement.Rebudget(BudgetMs, controlMs),
            MemoryJudgement.Relimit(MemoryBytes, controlPeakBytes)
        );
}
