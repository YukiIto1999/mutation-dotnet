using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>追記を受け流し 保存もしない判定の記録</summary>
internal sealed class SilentJournal : IVerdictJournal
{
    /// <inheritdoc />
    public void Append(MutantId id, MutantVerdict verdict)
    {
    }

    /// <inheritdoc />
    public void Commit(SnapshotSaveRequest final)
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
