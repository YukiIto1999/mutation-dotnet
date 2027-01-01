using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>
/// 無変異の名簿の識別子で求められた実行
/// 実行先は事前活性化した変異の下でテストを発見したホスト
/// </summary>
/// <remarks>
/// data source の列挙を通る変異によるテストの識別子の変更かテストの増減
/// 名簿の変化そのものは検出に数えない扱い
/// </remarks>
public static class PreactivatedRuns
{
    /// <summary>
    /// 求められたテストの実行
    /// 変異の下で名簿が変わっていれば代わりに走らせるのは変異後の名簿の全テスト
    /// </summary>
    /// <remarks>
    /// 後に全体の実行が控える部分の要求では代わりを走らせない扱い
    /// 代わりを走らせると部分のつもりの実行の対象は全名簿
    /// </remarks>
    /// <param name="target">変異の下でテストを発見したホスト</param>
    /// <param name="run">無変異の名簿の識別子で求めた実行</param>
    /// <returns>
    /// 実行の結末
    /// 変異後の名簿を走らせたときは判定をその名簿の観測で裏付けさせるための名簿を添付
    /// </returns>
    public static WorkerResponse Run(ITestHost target, WorkerRequest.Run run)
    {
        var discovered = target.Discover();
        if (!Shifted(discovered, run))
        {
            return target.Run(run);
        }

        if (run.Partial)
        {
            return new WorkerResponse.Failed(
                "変異の下で名簿が変わり、部分として求めたテストが無い"
            );
        }

        return target.Run(run with { TestIds = discovered, RequireFullRoster = false }) switch
        {
            WorkerResponse.RunCompleted completed => completed with { MutatedRoster = discovered },
            WorkerResponse.Failed failed => failed with
            {
                Error =
                    $"変異の下で名簿が変わり、変異後の名簿 {discovered.Count} 件の実行を確かめられない: {failed.Error}",
            },
            var other => other,
        };
    }

    /// <summary>
    /// 発見した名簿が無変異の名簿から変わったかどうかの判定
    /// 要求したテストが無い場合か全件の要求で件数が違う場合は名簿が変わったと判定
    /// </summary>
    private static bool Shifted(IReadOnlyList<string> discovered, WorkerRequest.Run run)
    {
        var known = discovered.ToHashSet(StringComparer.Ordinal);
        return run.TestIds.Any(id => !known.Contains(id))
            || (run.RequireFullRoster && discovered.Count != run.TestIds.Count);
    }
}
