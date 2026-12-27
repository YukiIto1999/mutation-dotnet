using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>前回の保存から判定を継承する一対象の検査環境と、その走行の strict の制御</summary>
internal static class InheritingTarget
{
    /// <summary>既定の strict の制御</summary>
    internal static ExecutionSettings Strict { get; } =
        new(1, ValidateSurvivors: false, ExcludeStatic: false, DetectionMatrix: false);

    /// <summary>全変異に同じ判定を継承させる前回の保存</summary>
    internal static Func<IReadOnlyList<Mutant>, IReadOnlyDictionary<MutantId, MutantVerdict>> All(
        MutantVerdict verdict
    ) => mutants => mutants.ToDictionary(mutant => mutant.Id, _ => verdict);

    /// <summary>織り込んだ変異だけを持ち、その全件が同じ判定を継承できる一対象</summary>
    /// <param name="count">変異の件数</param>
    /// <param name="verdict">継承する判定</param>
    /// <param name="execute">実行の結果。不在なら全件を検出する</param>
    internal static FakePipeline Inheriting(
        int count,
        MutantVerdict verdict,
        Func<IReadOnlyList<MutantPlan>, OrchestrationResult>? execute = null
    ) =>
        new("Target")
        {
            Mutants = [.. Enumerable.Range(0, count).Select(FakePipeline.MutantOf)],
            OnInherit = All(verdict),
            OnExecute = execute,
        };
}
