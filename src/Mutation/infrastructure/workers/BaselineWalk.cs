using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

public static partial class BaselineExecution
{
    /// <summary>証明付き共有実行の根拠になる直列の不活性対照の観測</summary>
    /// <remarks>
    /// 新しい worker で全テストを単位ごとに直列に流して走らせた順とテストごとの被覆と fixture の共有を採る観測
    /// 変異は通る単位の最初の失敗で確定するので並列の一括対照で測った所要時間の短い単位からの走行
    /// 前のテストの残した状態に頼るテストは所要時間の短い単位からの順では失敗し得るので成功しなければ名簿の順でもう一度だけ採る観測
    /// どちらの順でも全テストの成功を観測できなければ理由を返し strict は新規 process での全件検査を続行
    /// </remarks>
    /// <param name="launch">不活性対照の起動情報</param>
    /// <param name="control">並列の一括対照の観測</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>対照と同じ並びに揃えた観測か使えない理由</returns>
    internal static async Task<Result<WalkBasis, string>> ObserveWalkAsync(
        WorkerLaunchPlan launch,
        BaselineProfile control,
        CancellationToken cancellation
    )
    {
        double[] costs = [.. control.Tests.Select(test => test.BaselineMs)];
        var cheapest = await ObserveOrderAsync(launch, control.Roster, costs, cancellation)
            .ConfigureAwait(false);
        return cheapest.IsFailed(out _, out _) && !cancellation.IsCancellationRequested
            ? await ObserveOrderAsync(launch, control.Roster, null, cancellation)
                .ConfigureAwait(false)
            : cheapest;
    }

    /// <summary>一つの並びでの直列の対照の観測</summary>
    private static async Task<Result<WalkBasis, string>> ObserveOrderAsync(
        WorkerLaunchPlan launch,
        TestRoster roster,
        IReadOnlyList<double>? costs,
        CancellationToken cancellation
    )
    {
        using var client = await StartCoverageWorkerAsync(launch).ConfigureAwait(false);
        var init = await InitAsync(client, launch, cancellation).ConfigureAwait(false);
        if (init.IsFailed(out var initFailure, out _))
        {
            return Result.Failed($"worker の初期化に失敗した ({initFailure})");
        }

        var request = new WorkerRequest.SerialControl(roster.Ids, costs);
        var observed = await client
            .SendAsync(request, TimeSpan.FromHours(2), cancellation)
            .ConfigureAwait(false);
        await client
            .SendAsync(
                new WorkerRequest.Shutdown(),
                TimeSpan.FromSeconds(10),
                CancellationToken.None
            )
            .ConfigureAwait(false);
        return observed switch
        {
            { EvidenceFailure: { } evidence } => Result.Failed(
                $"応答の記録に失敗した ({evidence})"
            ),
            { Response: WorkerResponse.SerialControlled controlled } => Basis(roster, controlled),
            { Response: WorkerResponse.Failed(var error) } => Result.Failed(
                $"worker が失敗を返した ({error})"
            ),
            _ => Result.Failed("直列の対照に応答がない"),
        };
    }

    /// <summary>
    /// 全テストの成功を観測した直列の対照を一括対照の並びに揃えた根拠
    /// 単位が名簿をちょうど一度ずつ覆うことの確認
    /// </summary>
    private static Result<WalkBasis, string> Basis(
        TestRoster roster,
        WorkerResponse.SerialControlled controlled
    )
    {
        var index = roster
            .Ids.Select((id, position) => (id, position))
            .ToDictionary(
                pair => pair.id,
                pair => new TestIndex(pair.position),
                StringComparer.Ordinal
            );
        var byId = new Dictionary<string, WorkerTestResult>(StringComparer.Ordinal);
        if (
            controlled.Tests.Count != index.Count
            || controlled.Tests.Any(test =>
                !index.ContainsKey(test.Id) || !byId.TryAdd(test.Id, test)
            )
        )
        {
            return Result.Failed(
                $"直列の結果 {controlled.Tests.Count} 件が名簿 {index.Count} 件と一対一に対応しない"
            );
        }
        if (!controlled.Tests.All(test => test.Passed))
        {
            return Result.Failed("直列の対照で全テストの成功を確認できない");
        }
        if (!controlled.SharedFixtureTests.All(index.ContainsKey))
        {
            return Result.Failed("fixture を共有するテストが名簿にない");
        }

        var covered = controlled.Units.SelectMany(unit => unit).ToArray();
        if (
            controlled.Units.Any(unit => unit.Count == 0)
            || covered.Length != index.Count
            || covered.Distinct(StringComparer.Ordinal).Count() != covered.Length
            || !covered.All(index.ContainsKey)
        )
        {
            return Result.Failed("実行の単位が名簿をちょうど一度ずつ覆わない");
        }

        var aligned = BaselineMapping.Map(
            roster.Ids.Select(id => byId[id]).ToArray(),
            controlled.Ambient
        );
        var shared = controlled.SharedFixtureTests.Select(id => index[id]).ToHashSet();
        IReadOnlyList<TestIndex>[] walk =
        [
            .. controlled.Units.Select(unit =>
                (IReadOnlyList<TestIndex>)[.. unit.Select(id => index[id])]
            ),
        ];
        return Result.Succeeded(
            new WalkBasis(walk, aligned.Coverage, aligned.Roster, aligned.Tests, shared)
        );
    }
}
