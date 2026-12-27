using Mutation.Platform;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>選別前名簿と照合した一回の全件実行の途中報告</summary>
internal sealed class PlatformMatrixStream(
    Guid runId,
    IReadOnlyList<string> expected,
    SwitchAccessor accessor,
    Action<WorkerResponse.MatrixBatch> publish
)
{
    private readonly object gate = new();
    private readonly HashSet<string> roster = expected.ToHashSet(StringComparer.Ordinal);
    private readonly Dictionary<string, PlatformEvent> terminals = new(StringComparer.Ordinal);
    private HashSet<string>? discoveries;
    private readonly List<string> passed = [];
    private readonly List<string> failed = [];
    private bool verified;
    private bool invalid;

    /// <summary>最終応答にも引き継ぐ同じ活性化区間の到達</summary>
    internal bool Reached { get; private set; }

    internal void Roster(string? defect)
    {
        lock (gate)
        {
            if (
                defect is not null
                || verified
                || roster.Count == 0
                || roster.Count != expected.Count
                || roster.Any(string.IsNullOrWhiteSpace)
            )
                Reject(defect ?? "ambiguous pre-filter discovery roster");
            else
                verified = true;
        }
    }

    internal void Fault(string reason)
    {
        lock (gate)
            Reject(reason);
    }

    private void Reject(string reason)
    {
        if (invalid)
            return;
        invalid = true;
        publish(new WorkerResponse.MatrixBatch(runId, [], [], null, reason));
    }

    internal void Frame(List<PlatformEvent> events, int start)
    {
        lock (gate)
        {
            if (invalid || start == events.Count)
                return;
            Reached = Reached || accessor.TakeReached();
            passed.Clear();
            failed.Clear();
            for (var i = start; i < events.Count; i++)
            {
                var update = events[i];
                PlatformRoster.Record(roster, terminals, ref discoveries, update);
                if (update.State == "passed")
                    passed.Add(update.Uid);
                else if (
                    Reached
                    && update.State is ("failed" or "error")
                    && !update.Detail.Contains(
                        InjectionContract.HitLimitMarker,
                        StringComparison.Ordinal
                    )
                )
                    failed.Add(update.Uid);
            }
            if (verified && (passed.Count != 0 || failed.Count != 0))
                publish(new WorkerResponse.MatrixBatch(runId, passed, failed, Reached));
        }
    }
}
