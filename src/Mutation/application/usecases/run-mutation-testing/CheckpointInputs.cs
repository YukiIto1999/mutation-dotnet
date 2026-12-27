using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>全対象の入力の指紋を再開記録に照合させてから行う、再開記録の受理</summary>
internal static class CheckpointInputs
{
    /// <summary>検証可能な入力が全対象でそろったときだけ行う再開記録の受理</summary>
    /// <param name="checkpoint">開いた再開記録</param>
    /// <param name="targets">実行順の準備結果</param>
    /// <param name="progress">入力を照合してから token を提示する通知先</param>
    /// <returns>受理できなかった理由。受理したなら不在</returns>
    public static PipelineFailure? AcceptCheckpoint(
        IRunCheckpoint? checkpoint,
        IReadOnlyList<Result<PreparedTarget, PipelineFailure>> targets,
        Action<RunProgress> progress
    )
    {
        if (checkpoint is null)
        {
            return null;
        }

        var inputs = new string[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            if (targets[index].IsFailed(out var failed, out var prepared))
            {
                return failed.Failure;
            }

            // 再開した走行は、止まるまでに確定した判定を継承の照合なしに合わせて読むので、build し直す全 project の入力の一致も求める
            if (
                prepared.Identity.IsFailed(out var unverified, out var identity)
                || identity.Replay.IsFailed(out unverified, out var replay)
            )
            {
                return new PipelineFailure.ContinuationUnavailable(
                    $"対象の入力の指紋を取得できません: {unverified.Failure}"
                );
            }

            inputs[index] = $"{identity.Fingerprint}\n{replay}";
        }

        var failure = checkpoint.AcceptInputs(inputs);
        if (failure is null)
        {
            progress(
                new RunProgress.CheckpointReady(
                    checkpoint.Token,
                    checkpoint.IsResume,
                    checkpoint.AttemptDirectory
                )
            );
        }
        return failure;
    }
}
