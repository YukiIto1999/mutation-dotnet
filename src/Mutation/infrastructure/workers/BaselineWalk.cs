using Mutation.Domain;
using Mutation.Protocol;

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
    /// <returns>対照と同じ並びに揃えた観測。使えなければ不在</returns>
    internal static async Task<WalkBasis?> ObserveWalkAsync(WorkerLaunchPlan launch, TestRoster roster, CancellationToken cancellation)
    {
        using var client = await StartCoverageWorkerAsync(launch).ConfigureAwait(false);
        var init = await InitAsync(client, launch, cancellation).ConfigureAwait(false);
        if (init.IsFailed(out _, out var opened) || !opened.SupportsStep)
        {
            return null;
        }

        var request = new WorkerRequest.Baseline(roster.Ids, AttributeCoverage: true) { RecordOrder = true };
        var observed = await client.SendAsync(request, TimeSpan.FromHours(2), cancellation).ConfigureAwait(false);
        await client.SendAsync(new WorkerRequest.Shutdown(), TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        return observed is { EvidenceFailure: null, Response: WorkerResponse.Baselined baselined } ? Basis(roster, baselined) : null;
    }

    /// <summary>直列の観測を対照の並びに揃えた根拠。全テストの成功と、単位が名簿をちょうど一度ずつ覆うことを確かめる</summary>
    private static WalkBasis? Basis(TestRoster roster, WorkerResponse.Baselined baselined)
    {
        var index = roster.Ids.Select((id, position) => (id, position)).ToDictionary(pair => pair.id, pair => new TestIndex(pair.position), StringComparer.Ordinal);
        var byId = baselined.Tests.ToDictionary(test => test.Id, StringComparer.Ordinal);
        var covered = baselined.WalkUnits?.SelectMany(unit => unit).ToArray();
        if (baselined.WalkUnits is not { } units || covered is null || units.Any(unit => unit.Count == 0)
            || byId.Count != index.Count || baselined.Tests.Count != index.Count
            || !index.Keys.All(byId.ContainsKey) || byId.Values.Any(test => test.Status != WorkerContract.StatusPassed)
            || covered.Length != index.Count || covered.Distinct(StringComparer.Ordinal).Count() != covered.Length || !covered.All(index.ContainsKey))
        {
            return null;
        }

        var aligned = BaselineMapping.Map(roster.Ids.Select(id => byId[id]).ToArray(), baselined.Ambient);
        var shared = (baselined.SharedFixtureTests ?? []).Where(index.ContainsKey).Select(id => index[id]).ToHashSet();
        IReadOnlyList<TestIndex>[] walk = [.. units.Select(unit => (IReadOnlyList<TestIndex>)[.. unit.Select(id => index[id])])];
        return new WalkBasis(walk, aligned.Coverage, aligned.Roster, aligned.Tests, shared);
    }
}
