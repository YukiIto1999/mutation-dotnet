using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

public sealed partial class WorkerClient
{
    /// <summary>全フレームに共通の期限を持つ隔離実行の応答</summary>
    private async Task<WorkerExchange> ReadMatrixAsync(MatrixReceipts receipts, Task<string?> first, int seq, TimeSpan timeout,
        StreamWriter? writer, CancellationToken cancellation)
    {
        string? recordFailure;
        string? line = null;
        string? stop = null;
        WorkerResponse? response = null;
        var expired = false;
        try
        {
            (line, response, recordFailure) = await ReadMatrixFramesAsync(receipts, first, seq, timeout, writer, cancellation).ConfigureAwait(false);
            if (recordFailure is not null) return new WorkerExchange(null, output.Take()) { EvidenceFailure = recordFailure };
            if (line is null) await AwaitExitNoticeAsync().ConfigureAwait(false);
            if (receipts.Defect is { } defect) throw new InvalidDataException(defect);
            if (line is not null && !FinalMatrixResponse(response, receipts))
                throw new InvalidDataException("invalid final matrix response or disagreement with terminal receipts");
        }
        catch (InvalidDataException error)
        {
            Kill();
            stop = "invalid-matrix-response";
            response = new WorkerResponse.Failed(error.Message);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException)
        {
            (stop, expired) = await StopAsync(error, cancellation.IsCancellationRequested).ConfigureAwait(false);
            if (receipts.Defect is { } defect)
            {
                response = new WorkerResponse.Failed(defect);
                expired = false;
            }
        }

        if (writer is not null && await WriteOutcomeAsync(writer, seq, stop is null && response is not null, line, stop).ConfigureAwait(false) is { } saveError)
            return new WorkerExchange(null, output.Take()) { EvidenceFailure = saveError };
        return new WorkerExchange(response, output.Take(), expired)
        {
            Interrupted = response is null && !cancellation.IsCancellationRequested && receipts.Count != 0 ? receipts : null,
        };
    }

    private async Task<(string? Line, WorkerResponse? Final, string? WriteFailure)> ReadMatrixFramesAsync(
        MatrixReceipts receipts, Task<string?> first, int seq, TimeSpan timeout, StreamWriter? writer, CancellationToken cancellation)
    {
        var start = timing.Clock.GetTimestamp();
        var pending = first;
        while (true)
        {
            var remaining = timeout - timing.Clock.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) throw new TimeoutException();
            var line = await timing.WaitAsync(pending, process.Id, seq, remaining, cancellation).ConfigureAwait(false);
            if (line is null) return (null, null, null);
            var response = Parse(line);
            if (response is not WorkerResponse.MatrixBatch batch) return (line, response, null);
            if (writer is not null && await WriteEvidenceAsync(writer, $"{{\"seq\":{seq},\"progress\":{line}}}", false).ConfigureAwait(false) is { } failure)
                return (null, null, failure);
            receipts.Receive(batch);
            pending = channel.ReadAsync();
        }
    }

    private static bool FinalMatrixResponse(WorkerResponse? response, MatrixReceipts receipts) => response switch
    {
        WorkerResponse.Failed => true,
        WorkerResponse.RunCompleted final => receipts.Agrees(final),
        _ => false,
    };
}
