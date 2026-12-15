using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一つの走行を占有する再開記録の操作</summary>
public interface IRunCheckpoint : IDisposable
{
    /// <summary>再開時にも変わらない走行の識別子</summary>
    string Token { get; }

    /// <summary>中断した走行を明示的に再開する呼び出しかどうか</summary>
    bool IsResume { get; }

    /// <summary>同じ走行の試行間で共有する build の作業 directory</summary>
    string WorkDirectory { get; }

    /// <summary>前の試行の判定記録を書き換えない今回専用の directory</summary>
    string AttemptDirectory { get; }

    /// <summary>対象順の入力指紋の確定と再開元との照合</summary>
    /// <param name="inputs">対象ごとの検証可能な入力指紋の列</param>
    /// <returns>永続化か照合に失敗した理由。受理したなら不在</returns>
    PipelineFailure? AcceptInputs(IReadOnlyList<string> inputs);

    /// <summary>中断せず終わった走行を再開不可にする確定</summary>
    /// <returns>確定に失敗した理由。確定したなら不在</returns>
    PipelineFailure? Finish();
}
