using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一回の実行で段階と対象を跨いで共有する文脈</summary>
/// <param name="Request">一回の変異検査の入力</param>
/// <param name="Layout">出力 directory 配下の置き場の取り決め</param>
/// <param name="Host">
/// この実行が worker を起動する host
/// 再利用の同一性を捕捉した値と同じで全対象の起動情報に使う値
/// </param>
/// <param name="Progress">進行を伝える通知先</param>
/// <param name="Cancellation">取り消しの要求</param>
internal sealed record PipelineSession(
    RunRequest Request,
    RunLayout Layout,
    WorkerHost Host,
    Action<RunProgress> Progress,
    CancellationToken Cancellation
)
{
    /// <summary>
    /// この走行の全対象の build と特定にかかった時間
    /// 基準経路の子 process の期限の目安
    /// </summary>
    public TimeSpan BuildElapsed { get; init; }
}
