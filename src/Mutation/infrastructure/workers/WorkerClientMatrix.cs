using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>全フレームに共通の期限を持つ隔離実行の応答</summary>
    private async Task<WorkerExchange> ReadMatrixAsync(
        MatrixReceipts receipts,
        Task<string?> first,
        int seq,
        TimeSpan timeout,
        StreamWriter? writer,
        CancellationToken cancellation
    )
    {
        string? recordFailure;
        string? line = null;
        string? stop = null;
        WorkerResponse? response = null;
        Overrun? overrun = null;
        try
        {
            (line, response, recordFailure) = await ReadMatrixFramesAsync(
                    receipts,
                    first,
                    seq,
                    timeout,
                    writer,
                    cancellation
                )
                .ConfigureAwait(false);
            if (recordFailure is not null)
                return new WorkerExchange(null) { EvidenceFailure = recordFailure };
            if (line is null)
                await AwaitExitNoticeAsync().ConfigureAwait(false);
            RejectInvalidEnd(line, response, receipts);
        }
        catch (InvalidDataException error)
        {
            Kill();
            stop = "invalid-matrix-response";
            response = new WorkerResponse.Failed(error.Message);
        }
        catch (Exception error)
            when (error is TimeoutException or OperationCanceledException or IOException)
        {
            (stop, overrun) = await StopAsync(error, cancellation.IsCancellationRequested)
                .ConfigureAwait(false);
            if (receipts.Defect is { } defect)
            {
                response = new WorkerResponse.Failed(defect);
                overrun = null;
            }
        }

        if (
            await RecordOutcomeAsync(writer, seq, line, stop, response).ConfigureAwait(false) is
            { } saveError
        )
            return new WorkerExchange(null) { EvidenceFailure = saveError };
        return new WorkerExchange(response, overrun)
        {
            Interrupted = Interrupted(response, receipts, cancellation),
        };
    }

    /// <summary>
    /// 隔離実行の応答か停止理由の証跡
    /// 止めた worker の応答は受け入れずに記録
    /// 証跡を取らない走行では記録なし
    /// </summary>
    /// <param name="writer">証跡を保存する場合の書き込み口</param>
    /// <param name="seq">交換の連番</param>
    /// <param name="line">worker から読んだ最終応答の一行</param>
    /// <param name="stop">worker を止めた理由</param>
    /// <param name="response">最終応答の解釈</param>
    /// <returns>記録できなかった理由(成功なら不在)</returns>
    private Task<string?> RecordOutcomeAsync(
        StreamWriter? writer,
        int seq,
        string? line,
        string? stop,
        WorkerResponse? response
    ) =>
        writer is null
            ? Task.FromResult<string?>(null)
            : WriteOutcomeAsync(writer, seq, stop is null && response is not null, line, stop);

    /// <summary>
    /// 受領に欠陥がある場合か最終応答が終端の受領と合わない場合に最終応答を拒否する処理
    /// 違反は InvalidDataException
    /// </summary>
    /// <param name="line">最終応答の一行(接続が閉じたなら不在)</param>
    /// <param name="response">最終応答の解釈</param>
    /// <param name="receipts">途中通知で受けた受領</param>
    /// <exception cref="InvalidDataException">受領の欠陥か最終応答の不一致</exception>
    private static void RejectInvalidEnd(
        string? line,
        WorkerResponse? response,
        MatrixReceipts receipts
    )
    {
        if (receipts.Defect is { } defect)
            throw new InvalidDataException(defect);
        if (line is not null && !FinalMatrixResponse(response, receipts))
            throw new InvalidDataException(
                "invalid final matrix response or disagreement with terminal receipts"
            );
    }

    /// <summary>最終応答のないまま途切れた取り消しでない隔離実行の受領(受領が一件もなければ不在)</summary>
    /// <param name="response">最終応答</param>
    /// <param name="receipts">途中通知で受けた受領</param>
    /// <param name="cancellation">呼び出し側の取り消しの要求</param>
    /// <returns>途切れた実行の受領</returns>
    private static MatrixReceipts? Interrupted(
        WorkerResponse? response,
        MatrixReceipts receipts,
        CancellationToken cancellation
    ) =>
        response is null && !cancellation.IsCancellationRequested && receipts.Count != 0
            ? receipts
            : null;

    /// <summary>
    /// 期限内に届く途中通知の受領と最終応答の一行
    /// 証跡の保存に失敗したときの理由
    /// </summary>
    private async Task<(
        string? Line,
        WorkerResponse? Final,
        string? WriteFailure
    )> ReadMatrixFramesAsync(
        MatrixReceipts receipts,
        Task<string?> first,
        int seq,
        TimeSpan timeout,
        StreamWriter? writer,
        CancellationToken cancellation
    )
    {
        var start = timing.Clock.GetTimestamp();
        var pending = first;
        while (true)
        {
            var remaining = timeout - timing.Clock.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException();
            var line = await timing
                .WaitAsync(pending, process.Id, seq, remaining, cancellation)
                .ConfigureAwait(false);
            var response = line is null ? null : Parse(line);
            // 上限を超えて止めた worker の書きかけの行は応答の欠陥に非該当
            if (response is null && sampling.Exceeded is not null)
                throw new IOException("the worker was stopped at its memory limit");
            if (response is not WorkerResponse.MatrixBatch batch)
                return (line, response, null);
            if (
                writer is not null
                && await WriteEvidenceAsync(writer, $"{{\"seq\":{seq},\"progress\":{line}}}", false)
                    .ConfigureAwait(false)
                    is { } failure
            )
                return (null, null, failure);
            receipts.Receive(batch);
            pending = channel.ReadAsync();
        }
    }

    /// <summary>最終応答が失敗の通知か終端の受領と合う完了かの判定</summary>
    private static bool FinalMatrixResponse(WorkerResponse? response, MatrixReceipts receipts) =>
        response switch
        {
            WorkerResponse.Failed => true,
            WorkerResponse.RunCompleted final => receipts.Agrees(final),
            _ => false,
        };
}
