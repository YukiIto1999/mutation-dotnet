using Mutation.Domain;

namespace Mutation.Infrastructure.Reports;

public static partial class StrykerReport
{
    /// <summary>変異ごとに判定を確かめた方法の名前を引く表</summary>
    /// <remarks>
    /// `walk` は証明付き共有実行
    /// `isolated` は新規 process の検査
    /// `shared` は review の共有 worker で事前状態を確かめない検査
    /// `probe` は対象を compile した build の csc と同じ compiler の検査器での拒否
    /// `source` は単体ソースの build
    /// `compiler` は一括コンパイルの拒否
    /// `coverage` は対照のどちらも到達しなかったこと
    /// `inherited` は前回の保存からの継承
    /// 実行を伴う判定はその変異を最初に判定した実行の形での表記
    /// </remarks>
    /// <param name="result">実行全体の確定結果</param>
    private sealed class Proofs(MutationRunResult result)
    {
        /// <summary>strict の走行か</summary>
        private readonly bool strict =
            result.ExecutionPolicy?.StartsWith("strict", StringComparison.Ordinal) == true;

        /// <summary>変異を最初に判定した実行の記録(対象ごと)</summary>
        private readonly Dictionary<TargetResult, Dictionary<MutantId, MutantTiming>> first =
            result.Completed.ToDictionary(
                target => target,
                target =>
                    target
                        .MutantTimings.GroupBy(entry => entry.MutantId)
                        .ToDictionary(group => group.Key, group => group.First()),
                (IEqualityComparer<TargetResult>)ReferenceEqualityComparer.Instance
            );

        /// <summary>
        /// 判定を確かめた方法の名前
        /// 判定に実行が要らなかったか判定を確かめていなければ不在
        /// </summary>
        /// <param name="target">対象の確定結果</param>
        /// <param name="mutant">変異</param>
        /// <param name="verdict">変異の判定</param>
        /// <returns>方法の名前か不在</returns>
        public string? Of(TargetResult target, Mutant mutant, MutantVerdict verdict)
        {
            if (target.InheritedMutantIds?.Contains(mutant.Id) == true)
            {
                return "inherited";
            }

            if (target.ProbeMutantIds?.Contains(mutant.Id) == true)
            {
                return "probe";
            }

            if (target.SourceMutantIds?.Contains(mutant.Id) == true)
            {
                return "source";
            }

            return (verdict, first[target].GetValueOrDefault(mutant.Id)) switch
            {
                (MutantVerdict.CompileError, _) => "compiler",
                (MutantVerdict.NoCoverage, null) => "coverage",
                (_, { Isolated: true }) => "isolated",
                (_, not null) => strict ? "walk" : "shared",
                _ => null,
            };
        }
    }
}
