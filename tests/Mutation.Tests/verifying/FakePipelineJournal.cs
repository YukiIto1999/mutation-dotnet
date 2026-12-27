using Mutation.Domain;
using Mutation.Application;

namespace Mutation.Tests;

/// <summary>判定の記録の開始、追記、確定を記録する port の代役</summary>
internal sealed partial class FakePipeline
{
    /// <summary>判定の記録を始めるか始め直したときの、その時点で分かっている判定の保存の内容。呼び出しごとに一つ</summary>
    public List<SnapshotSaveRequest> Begun { get; } = [];

    /// <inheritdoc />
    public IVerdictJournal Begin(SnapshotSaveRequest checkpoint)
    {
        Begun.Add(checkpoint);
        return new Journal(this);
    }

    /// <summary>記録に追記した判定。追記した順に一つずつ</summary>
    public List<(MutantId Id, MutantVerdict Verdict)> Appended { get; } = [];

    /// <summary>記録を確定した保存の内容。確定ごとに一つ</summary>
    public List<SnapshotSaveRequest> Saved { get; } = [];

    /// <summary>追記と確定をこの環境に記録する、判定の記録</summary>
    /// <param name="owner">検査環境</param>
    private sealed class Journal(FakePipeline owner) : IVerdictJournal
    {
        /// <inheritdoc />
        public void Append(MutantId id, MutantVerdict verdict)
        {
            lock (owner.Appended)
            {
                owner.Appended.Add((id, verdict));
            }
        }

        /// <inheritdoc />
        public void Restart(SnapshotSaveRequest checkpoint) => owner.Begun.Add(checkpoint);

        /// <inheritdoc />
        public void Commit(SnapshotSaveRequest final) => owner.Saved.Add(final);

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
