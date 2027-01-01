using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>一つの出力先へ書く走行を一つに限る占有</summary>
internal static class OutputOwnership
{
    /// <summary>占有する file の名前</summary>
    /// <remarks>
    /// 終わった後も消さずに残す方針
    /// 消すと待たずに開いた二つの走行が別々の file を占有可能
    /// </remarks>
    private const string LockFile = "run.lock";

    /// <summary>
    /// 出力先の占有
    /// process が強制終了しても OS が占有を手放すため file が残っても次の走行に支障なし
    /// </summary>
    /// <param name="directory">占有する directory(無ければ作成)</param>
    /// <returns>破棄すると手放す占有か占有できない理由</returns>
    public static Result<IDisposable, PipelineFailure> Acquire(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            return Result.Succeeded<IDisposable>(
                new FileStream(
                    Path.Combine(directory, LockFile),
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None
                )
            );
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.OutputUnavailable(directory, error.Message)
            );
        }
    }
}
