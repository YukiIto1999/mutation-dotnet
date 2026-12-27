using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>一つの要求に worker から受理した最終セル</summary>
internal sealed class MatrixReceipts(Guid runId, IReadOnlyList<string> requested)
{
    private readonly HashSet<string> expected = requested.ToHashSet(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> cells = new(StringComparer.Ordinal);
    private bool reached;

    internal int Count => cells.Count;
    internal string? Defect { get; private set; }

    internal void Receive(WorkerResponse.MatrixBatch batch) => Defect ??= Accept(batch);

    private string? Accept(WorkerResponse.MatrixBatch batch)
    {
        if (
            batch.RunId != runId
            || runId == Guid.Empty
            || expected.Count == 0
            || expected.Count != requested.Count
        )
            return "ambiguous matrix request or mismatched execution ID";
        if (batch.Fault is { } fault)
            return fault;
        if (
            batch.Reached is not { } observed
            || batch.PassedIds is null
            || batch.FailedIds is null
            || (batch.FailedIds.Count == 0 && batch.PassedIds.Count == 0)
        )
            return "missing matrix batch evidence";
        if (!observed && (reached || batch.FailedIds.Count != 0))
            return "missing reach evidence for matrix batch";
        reached = observed;
        return Add(batch.PassedIds, false) ?? Add(batch.FailedIds, true);
    }

    private string? Add(IReadOnlyList<string> ids, bool failed)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            var uid = ids[i];
            if (
                string.IsNullOrWhiteSpace(uid)
                || !expected.Contains(uid)
                || !cells.TryAdd(uid, failed)
            )
                return $"unexpected or duplicate terminal matrix UID '{uid}'";
        }
        return null;
    }

    internal bool Agrees(WorkerResponse.RunCompleted final)
    {
        if (
            final.MatrixRunId != runId
            || (reached && final.Reached != true)
            || final.CompletedTestIds is not { } completed
            || final.FailedTestIds is not { } failed
        )
            return false;
        var failures = failed.ToHashSet(StringComparer.Ordinal);
        return expected.SetEquals(completed)
            && cells.All(pair => failures.Contains(pair.Key) == pair.Value);
    }

    internal DetectionRow Row(IReadOnlyList<TestIndex> order, TestRoster roster)
    {
        var passed = new List<TestIndex>();
        var failed = new List<TestIndex>();
        var unknown = new List<TestIndex>();
        foreach (var index in order)
        {
            if (!cells.TryGetValue(roster.Id(index), out var failure))
                unknown.Add(index);
            else
                (failure ? failed : passed).Add(index);
        }
        return new DetectionRow(order, failed, unknown)
        {
            MissingFinal = true,
            InterruptedRuns = [new InterruptedMatrixRun(runId, passed, failed)],
        };
    }
}
