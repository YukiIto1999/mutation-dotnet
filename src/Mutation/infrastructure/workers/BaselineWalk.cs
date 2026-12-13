using Mutation.Domain;
using Mutation.Protocol;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Workers;

public static partial class BaselineExecution
{
    /// <summary>証明付き共有実行の根拠になる、直列の不活性対照の観測</summary>
    /// <remarks>
    /// 新しい worker で全テストを単位ごとに直列に流し、走らせた順とテストごとの被覆と fixture の共有を採る
    /// 単位ごとの実行を持たないホスト、直列では全テストが成功しない場合、応答を得られない場合は不在を返し、strict は新規 process での全件検査を続ける
    /// </remarks>
    /// <param name="launch">不活性対照の起動情報</param>
    /// <param name="roster">並列の一括対照の名簿</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>対照と同じ並びに揃えた観測か、使えない理由</returns>
    internal static async Task<Result<WalkBasis, string>> ObserveWalkAsync(WorkerLaunchPlan launch, TestRoster roster, CancellationToken cancellation)
    {
        using var client = await StartCoverageWorkerAsync(launch).ConfigureAwait(false);
        var init = await InitAsync(client, launch, cancellation).ConfigureAwait(false);
        if (init.IsFailed(out var initFailure, out var opened))
        {
            return Result.Failed($"worker の初期化に失敗した ({initFailure})");
        }

        if (!opened.SupportsStep)
        {
            return Result.Failed("テストホストが単位ごとの実行を持たない");
        }

        var request = new WorkerRequest.Baseline(roster.Ids, AttributeCoverage: true) { RecordOrder = true };
        var observed = await client.SendAsync(request, TimeSpan.FromHours(2), cancellation).ConfigureAwait(false);
        await client.SendAsync(new WorkerRequest.Shutdown(), TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        return observed switch
        {
            { EvidenceFailure: { } evidence } => Result.Failed($"応答の記録に失敗した ({evidence})"),
            { Response: WorkerResponse.Baselined baselined } => Basis(roster, baselined),
            { Response: WorkerResponse.Failed(var error) } => Result.Failed($"worker が失敗を返した ({error})"),
            _ => Result.Failed("直列の対照に応答がない"),
        };
    }

    /// <summary>直列の観測を対照の並びに揃えた根拠。全テストの成功と、単位が名簿をちょうど一度ずつ覆うことを確かめる</summary>
    private static Result<WalkBasis, string> Basis(TestRoster roster, WorkerResponse.Baselined baselined)
    {
        var index = roster.Ids.Select((id, position) => (id, position)).ToDictionary(pair => pair.id, pair => new TestIndex(pair.position), StringComparer.Ordinal);
        var byId = baselined.Tests.ToDictionary(test => test.Id, StringComparer.Ordinal);
        if (byId.Count != index.Count || baselined.Tests.Count != index.Count || !index.Keys.All(byId.ContainsKey))
        {
            return Result.Failed($"直列の結果 {baselined.Tests.Count} 件が名簿 {index.Count} 件と一対一に対応しない");
        }

        var failing = roster.Ids.Where(id => byId[id].Status != WorkerContract.StatusPassed).ToArray();
        if (failing.Length > 0)
        {
            return Result.Failed(
                $"直列では {failing.Length} 件のテストが成功しない (例: {string.Join(", ", failing.Take(3).Select(id => $"{byId[id].Name} {byId[id].Status}"))})");
        }

        var covered = baselined.WalkUnits?.SelectMany(unit => unit).ToArray();
        if (baselined.WalkUnits is not { } units || covered is null || units.Any(unit => unit.Count == 0)
            || covered.Length != index.Count || covered.Distinct(StringComparer.Ordinal).Count() != covered.Length || !covered.All(index.ContainsKey))
        {
            return Result.Failed("実行の単位が名簿をちょうど一度ずつ覆わない");
        }

        var aligned = BaselineMapping.Map(roster.Ids.Select(id => byId[id]).ToArray(), baselined.Ambient);
        var shared = (baselined.SharedFixtureTests ?? []).Where(index.ContainsKey).Select(id => index[id]).ToHashSet();
        IReadOnlyList<TestIndex>[] walk = [.. units.Select(unit => (IReadOnlyList<TestIndex>)[.. unit.Select(id => index[id])])];
        return Result.Succeeded(new WalkBasis(walk, aligned.Coverage, aligned.Roster, aligned.Tests, shared));
    }
}
