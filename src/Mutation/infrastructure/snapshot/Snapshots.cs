using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>snapshot file による ISnapshots の adapter</summary>
public sealed class Snapshots : ISnapshots
{
    /// <inheritdoc />
    public TargetResult? TryRebuild(string snapshotPath, ReuseIdentity? identity, string targetName)
    {
        var document = SnapshotStore.Load(snapshotPath);
        return SnapshotReconstruction.IsFullMatch(document, identity)
            ? SnapshotReconstruction.Rebuild(document, targetName)
            : null;
    }

    /// <inheritdoc />
    public Inheritance Inherit(InheritanceQuery query)
    {
        var document = SnapshotStore.Load(query.SnapshotPath);
        return new Inheritance(
            SnapshotReuse.Inheritable(document, query),
            SnapshotReuse.GapOf(document, query.Identity)
        );
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<MutantId, string> PriorKillers(
        string snapshotPath,
        IReadOnlyList<Mutant> mutants
    ) => SnapshotReuse.PriorKillers(SnapshotStore.Load(snapshotPath), mutants);

    /// <inheritdoc />
    public IVerdictJournal Begin(SnapshotSaveRequest checkpoint) => new SnapshotJournal(checkpoint);
}
