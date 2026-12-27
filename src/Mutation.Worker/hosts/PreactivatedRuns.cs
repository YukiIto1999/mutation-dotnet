using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>事前活性化した変異の下でテストを発見したホストでの、無変異の名簿の識別子で求められた実行</summary>
/// <remarks>data source の列挙を通る変異は、テストの識別子を変えるか、テストを増減させる。名簿の変化そのものは検出に数えない</remarks>
public static class PreactivatedRuns
{
    /// <summary>求められたテストの実行。変異の下で名簿が変わっていれば、変異後の名簿の全テストを代わりに走らせる</summary>
    /// <remarks>後に全体の実行が控える部分の要求では代わりを走らせない。走らせると、部分のつもりの実行が全名簿になる</remarks>
    /// <param name="target">変異の下でテストを発見したホスト</param>
    /// <param name="run">無変異の名簿の識別子で求めた実行</param>
    /// <returns>実行の結末。変異後の名簿を走らせたときは、判定をその名簿の観測で裏付けさせるための名簿を添える</returns>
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

    /// <summary>発見した名簿が無変異の名簿から変わったか。要求したテストが無いか、全件の要求で件数が違えば変わったとみなす</summary>
    private static bool Shifted(IReadOnlyList<string> discovered, WorkerRequest.Run run)
    {
        var known = discovered.ToHashSet(StringComparer.Ordinal);
        return run.TestIds.Any(id => !known.Contains(id))
            || (run.RequireFullRoster && discovered.Count != run.TestIds.Count);
    }
}
