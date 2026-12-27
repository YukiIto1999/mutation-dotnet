namespace Mutation.Domain;

/// <summary>変異一件を検査するための実行計画</summary>
/// <param name="MutantId">対象の変異の連番</param>
/// <param name="Execution">判定を確定させる実行形</param>
/// <param name="NoCoverageIfUnreached">
/// 新規 host で発見した全テストを完了し、どれも失敗せず、活性の変異の枝へ一度も入らなかったときに、未被覆と確定してよいか。
/// strict の計画が、基準実行でもどのテストも、テスト境界の外も、static 初期化もこの変異を通らなかったときだけ真にする。基準実行と新規 host の観測の両方が要る
/// </param>
public sealed record MutantPlan(
    MutantId MutantId,
    MutantExecution Execution,
    bool NoCoverageIfUnreached = false
);
