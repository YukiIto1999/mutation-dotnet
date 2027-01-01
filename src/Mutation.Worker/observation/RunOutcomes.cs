using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>失敗の観測から run の結末の値への変換</summary>
public static class RunOutcomes
{
    /// <summary>最初の失敗の有無と probe 上限超過からの結末の決定</summary>
    /// <param name="killerTest">最初に失敗したテストの表示名(失敗がなければ不在)</param>
    /// <param name="hitLimitExceeded">最初の失敗が probe 上限超過によるものか</param>
    /// <returns>killed / survived / hitlimit のいずれか</returns>
    public static string From(string? killerTest, bool hitLimitExceeded) =>
        (killerTest, hitLimitExceeded) switch
        {
            (null, _) => WorkerContract.OutcomeSurvived,
            (_, true) => WorkerContract.OutcomeHitLimit,
            _ => WorkerContract.OutcomeKilled,
        };

    /// <summary>観測の記録からの run の応答の組み立て</summary>
    /// <remarks>
    /// 検出を決める根拠は要求したテストの失敗の観測だけ
    /// 失敗がないときに生存とするのは要求した全テストの成功を観測しテスト結果の外の異常もない場合だけ
    /// それ以外は skip・結果の欠落・基盤の異常を生存に見せずに返す理由付きの失敗の応答
    /// </remarks>
    /// <param name="observation">run で観測した記録</param>
    /// <param name="ms">実行の所要時間</param>
    /// <param name="reached">活性の変異の枝へ実行が一度でも入ったか</param>
    /// <returns>結末を決めた run の応答か判定を確かめられなかった失敗の応答</returns>
    public static WorkerResponse Settle(RunObservation observation, double ms, bool reached)
    {
        if (observation.Faults.Count > 0)
        {
            return new WorkerResponse.Failed(
                $"テスト結果の外で異常を観測し、判定を裏付けられない: {string.Join(" / ", observation.Faults)}"
            );
        }

        if (observation.KillerTest is null && Unverified(observation) is { } reason)
        {
            return new WorkerResponse.Failed(reason);
        }

        return new WorkerResponse.RunCompleted(
            From(observation.KillerTest, observation.HitLimitExceeded),
            observation.KillerTest,
            observation.StartedTests,
            ms,
            reached,
            [.. observation.FailedTestIds],
            [.. observation.CompletedTestIds]
        );
    }

    /// <summary>失敗のない run で生存を言えない理由(全テストの成功を観測していれば不在)</summary>
    private static string? Unverified(RunObservation observation)
    {
        var skipped = observation.SkippedTestIds();
        var missing = observation.MissingTestIds();
        if (skipped.Count == 0 && missing.Count == 0)
        {
            return null;
        }

        var parts = new List<string>(2);
        if (skipped.Count > 0)
        {
            parts.Add($"skip か判定不能の結果 {skipped.Count} 件: {TestSelection.Sample(skipped)}");
        }

        if (missing.Count > 0)
        {
            parts.Add($"結果のないテスト {missing.Count} 件: {TestSelection.Sample(missing)}");
        }

        return $"要求したテストの全件の成功を観測できず、生存を確かめられない。{string.Join("、", parts)}";
    }
}
