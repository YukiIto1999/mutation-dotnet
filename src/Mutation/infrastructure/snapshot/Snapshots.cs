using Mutation.Domain;
using Mutation.Application;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>snapshot file による ISnapshots の adapter</summary>
public sealed class Snapshots : ISnapshots
{
    /// <inheritdoc />
    public TargetResult? TryRebuild(
        string snapshotPath,
        ReuseIdentity? identity,
        string testAssemblyPath,
        string targetName
    )
    {
        var document = SnapshotStore.Load(snapshotPath);
        if (!SnapshotReconstruction.IsFullMatch(document, identity?.Fingerprint, testAssemblyPath))
        {
            return null;
        }

        return SnapshotReconstruction.Rebuild(document!, targetName);
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<MutantId, MutantVerdict> Inherit(InheritanceQuery query) =>
        SnapshotReuse.Inheritable(SnapshotStore.Load(query.SnapshotPath), query);

    /// <inheritdoc />
    public IReadOnlyDictionary<MutantId, string> PriorKillers(string snapshotPath, IReadOnlyList<Mutant> mutants) =>
        SnapshotReuse.PriorKillers(SnapshotStore.Load(snapshotPath), mutants);

    /// <inheritdoc />
    public IVerdictJournal Begin(SnapshotSaveRequest checkpoint) => new SnapshotJournal(checkpoint);
}
