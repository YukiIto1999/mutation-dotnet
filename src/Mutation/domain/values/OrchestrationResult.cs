using System.Collections.Immutable;

namespace Mutation.Domain;

/// <summary>変異ごとのテスト実行全体の集計</summary>
/// <param name="Verdicts">変異の連番から確定結果への対応</param>
/// <param name="Timings">変異ごとの所要時間の記録</param>
/// <param name="WorkerRestarts">時間切れなどで worker を作り直した回数</param>
/// <param name="Detections">検出行列を求めた実行での変異の連番から検出行列の行への対応</param>
public sealed record OrchestrationResult(
    IReadOnlyDictionary<MutantId, MutantVerdict> Verdicts,
    IReadOnlyList<MutantTiming> Timings,
    int WorkerRestarts,
    IReadOnlyDictionary<MutantId, DetectionRow> Detections
)
{
    /// <summary>一件も実行していない集計</summary>
    public static OrchestrationResult None { get; } =
        new(
            ImmutableDictionary<MutantId, MutantVerdict>.Empty,
            [],
            0,
            ImmutableDictionary<MutantId, DetectionRow>.Empty
        );

    /// <summary>再検証した変異の暫定結果を置き換えた集計</summary>
    /// <param name="later">再検証した変異だけの集計(未判定も暫定結果の置換対象)</param>
    /// <returns>両方の実行を反映した集計</returns>
    public OrchestrationResult Overlaid(OrchestrationResult later)
    {
        var merged = new Dictionary<MutantId, MutantVerdict>(Verdicts);
        var detections = new Dictionary<MutantId, DetectionRow>(Detections);
        foreach (var (id, verdict) in later.Verdicts)
        {
            merged[id] = verdict;
            if (later.Detections.TryGetValue(id, out var row))
            {
                detections[id] = row;
            }
            else
            {
                detections.Remove(id);
            }
        }

        return new OrchestrationResult(
            merged,
            [.. Timings, .. later.Timings],
            WorkerRestarts + later.WorkerRestarts,
            detections
        );
    }
}
