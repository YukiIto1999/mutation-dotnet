namespace Mutation.Domain;

/// <summary>実行計画の算出で分かれた、実行が要る変異と即時確定の変異</summary>
/// <param name="Plans">テスト実行が要る変異の計画の列</param>
/// <param name="NoCoverageMutants">どのテストにも被覆されず即時確定する変異の連番。基準実行の被覆だけで決めるので review でだけ使う</param>
/// <param name="ExcludedStaticMutants">static 除外の指定で対象外にした変異の連番</param>
/// <param name="UnjudgedMutants">計画を立てる前提が欠け、実行しても判定を確定できない変異の連番と、その理由</param>
public sealed record SchedulingOutcome(
    IReadOnlyList<MutantPlan> Plans,
    IReadOnlyList<MutantId> NoCoverageMutants,
    IReadOnlyList<MutantId> ExcludedStaticMutants,
    IReadOnlyDictionary<MutantId, UnjudgedCause> UnjudgedMutants
);
