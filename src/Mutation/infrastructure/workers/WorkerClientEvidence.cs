using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>要求された証跡の保存完了まで含む一件の交換</summary>
    /// <param name="directory">証跡の保存先</param>
    /// <param name="request">送る指示</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">worker の取り消しの要求</param>
    /// <returns>証跡を保存した交換か保存失敗の理由</returns>
    private async Task<WorkerExchange> SendWithEvidenceAsync(
        string directory,
        WorkerRequest request,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        StreamWriter writer;
        try
        {
            if (evidencePath is null)
            {
                Directory.CreateDirectory(directory);
                evidencePath = Path.Combine(directory, $"{process.Id}-{Guid.NewGuid():N}.jsonl");
            }

            writer = new StreamWriter(evidencePath, append: true);
        }
        catch (Exception error) when (IsEvidenceFileFailure(error))
        {
            Kill();
            return new WorkerExchange(null)
            {
                EvidenceFailure = DescribeEvidenceFailure("open", error),
            };
        }

        return await ExchangeAndCloseAsync(request, timeout, writer, cancellation)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 判定の前にこの交換専用の証跡を閉じる処理
    /// 書き込みと終了の両方が失敗したら伝えるのは先の失敗
    /// </summary>
    internal async Task<WorkerExchange> ExchangeAndCloseAsync(
        WorkerRequest request,
        TimeSpan timeout,
        StreamWriter writer,
        CancellationToken cancellation
    )
    {
        WorkerExchange exchange;
        string? closeFailure = null;
        try
        {
            exchange = await ExchangeAsync(request, timeout, writer, cancellation)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (IsEvidenceFileFailure(error))
            {
                closeFailure = DescribeEvidenceFailure("close", error);
            }
        }

        if (exchange.EvidenceFailure is not null || closeFailure is not null)
        {
            Kill();
        }

        return closeFailure is not null && exchange.EvidenceFailure is null
            ? new WorkerExchange(null) { EvidenceFailure = closeFailure }
            : exchange;
    }

    /// <summary>応答か停止理由の証跡への確定</summary>
    /// <param name="writer">この交換だけが所有する書き込み口</param>
    /// <param name="seq">交換の連番</param>
    /// <param name="accepted">応答行を解釈できたか</param>
    /// <param name="line">worker から読んだ応答行</param>
    /// <param name="stop">応答が無い場合の既知の停止理由</param>
    /// <returns>記録できなかった理由(成功なら不在)</returns>
    private Task<string?> WriteOutcomeAsync(
        StreamWriter writer,
        int seq,
        bool accepted,
        string? line,
        string? stop
    )
    {
        var reason = stop ?? (line is null ? "end-of-stream" : "invalid-response");
        var record = accepted
            ? $"{{\"seq\":{seq},\"response\":{line}}}"
            : $"{{\"seq\":{seq},\"stop\":\"{reason}\"}}";
        return WriteEvidenceAsync(writer, record, flush: false);
    }

    /// <summary>証跡 file への一行の記録</summary>
    /// <param name="writer">この交換だけが所有する書き込み口</param>
    /// <param name="line">要求か応答か停止理由を表す JSON</param>
    /// <param name="flush">要求を送る前に証跡を file へ反映する指定</param>
    /// <returns>記録できなかった理由(成功なら不在)</returns>
    private async Task<string?> WriteEvidenceAsync(StreamWriter writer, string line, bool flush)
    {
        try
        {
            await writer.WriteLineAsync(line).ConfigureAwait(false);
            if (flush)
            {
                await writer.FlushAsync().ConfigureAwait(false);
            }

            return null;
        }
        catch (Exception error) when (IsEvidenceFileFailure(error))
        {
            return DescribeEvidenceFailure("write", error);
        }
    }

    /// <summary>証跡保存の環境に起因する失敗の選別</summary>
    /// <param name="error">証跡 file 操作の例外</param>
    /// <returns>保存先の指定か file 操作に起因する失敗なら真</returns>
    private static bool IsEvidenceFileFailure(Exception error) =>
        error
            is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException;

    /// <summary>保存できなかった証跡の診断</summary>
    /// <param name="operation">失敗した file 操作</param>
    /// <param name="error">証跡 file 操作の例外</param>
    /// <returns>宛先と原因を示す診断</returns>
    private string DescribeEvidenceFailure(string operation, Exception error) =>
        $"could not {operation} worker evidence at '{evidencePath ?? evidenceDirectory}': {error.Message}";
}
