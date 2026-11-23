using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Mutation.Protocol;
using Mutation.Domain;

namespace Mutation.Infrastructure.Workers;

/// <summary>worker process 一つとの一行 JSON のやり取り</summary>
public sealed class WorkerClient : IDisposable
{
    /// <summary>一行 JSON の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>worker の process</summary>
    private readonly Process process;

    /// <summary>指示を流す側の匿名パイプ</summary>
    private readonly AnonymousPipeServerStream requestPipe;

    /// <summary>応答を受ける側の匿名パイプ</summary>
    private readonly AnonymousPipeServerStream responsePipe;

    /// <summary>指示の書き込み口</summary>
    private readonly StreamWriter requestWriter;

    /// <summary>応答の読み取り口</summary>
    private readonly StreamReader responseReader;

    /// <summary>実 stdout の回収と目印の待ち合わせ</summary>
    private readonly WorkerOutputBuffer output = new();

    /// <summary>有効にした走行だけに残す、この worker 専用の要求と応答の時系列</summary>
    private StreamWriter? evidence;

    /// <summary>送った指示の連番。目印との突き合わせに使う値</summary>
    private int sequence;

    private WorkerClient(
        Process process,
        AnonymousPipeServerStream requestPipe,
        AnonymousPipeServerStream responsePipe
    )
    {
        this.process = process;
        this.requestPipe = requestPipe;
        this.responsePipe = responsePipe;
        requestWriter = new StreamWriter(requestPipe, new UTF8Encoding(false)) { AutoFlush = true };
        responseReader = new StreamReader(responsePipe, new UTF8Encoding(false));
    }

    /// <summary>process が既に終了しているか</summary>
    public bool HasExited => process.HasExited;

    /// <summary>子孫を含む負荷を観測する worker の process ID</summary>
    internal int ProcessId => process.Id;

    /// <summary>worker process の起動</summary>
    /// <param name="host">worker を起動する host 実行体と worker assembly。環境を読み直さず、この値のとおりに起動する</param>
    /// <param name="resultsDirectory">worker 内のテスト実行体が成果物を書く directory</param>
    /// <param name="environment">worker へ渡す追加の環境変数</param>
    /// <returns>起動済みの worker</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">host 実行体の起動失敗</exception>
    public static WorkerClient Start(
        WorkerHost host,
        string resultsDirectory,
        IReadOnlyDictionary<string, string>? environment = null
    )
    {
        var requestPipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var responsePipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var startInfo = new ProcessStartInfo
        {
            FileName = host.ExecutablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(host.DllPath);
        startInfo.ArgumentList.Add("--request-handle");
        startInfo.ArgumentList.Add(requestPipe.GetClientHandleAsString());
        startInfo.ArgumentList.Add("--response-handle");
        startInfo.ArgumentList.Add(responsePipe.GetClientHandleAsString());
        startInfo.ArgumentList.Add("--results-directory");
        startInfo.ArgumentList.Add(resultsDirectory);
        // 短命な run を繰り返す worker では PGO の計装が JIT の固定費を増やす側に働く(cold full-suite 実測 16.7s → 12.8s)
        startInfo.Environment["DOTNET_TieredPGO"] = "0";
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                startInfo.Environment[key] = value;
            }
        }

        var process = new Process { StartInfo = startInfo };
        process.Start();

        requestPipe.DisposeLocalCopyOfClientHandle();
        responsePipe.DisposeLocalCopyOfClientHandle();
        var client = new WorkerClient(process, requestPipe, responsePipe);
        try
        {
            if (host.EvidenceDirectory is { } directory)
            {
                Directory.CreateDirectory(directory);
                client.evidence = new StreamWriter(Path.Combine(directory, $"{process.Id}-{Guid.NewGuid():N}.jsonl")) { AutoFlush = true };
            }

            client.StartDraining();
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>指示の送信と応答の待機。時間切れか取り消しなら process を殺した上での不在</summary>
    /// <param name="request">送る指示</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">取り消しの要求。要求を受けたら応答を待たずに process を殺す</param>
    /// <returns>応答と、その処理中に worker が実 stdout へ書いた行</returns>
    public async Task<WorkerExchange> SendAsync(WorkerRequest request, TimeSpan timeout, CancellationToken cancellation = default)
    {
        var mySequence = Interlocked.Increment(ref sequence);
        var json = JsonSerializer.Serialize(request, Serializer);
        await (evidence?.WriteLineAsync($"{{\"seq\":{mySequence},\"request\":{json}}}") ?? Task.CompletedTask).ConfigureAwait(false);
        try
        {
            await requestWriter.WriteLineAsync(json).ConfigureAwait(false);
        }
        catch (IOException)
        {
            await RecordStopAsync(mySequence, "broken-pipe").ConfigureAwait(false);
            return new WorkerExchange(null, output.Take());
        }

        string? line;
        try
        {
            line = await responseReader.ReadLineAsync(CancellationToken.None).AsTask().WaitAsync(timeout, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException)
        {
            var expired = error is TimeoutException && !cancellation.IsCancellationRequested;
            var reason = (expired, cancellation.IsCancellationRequested) switch
            {
                (true, _) => "deadline",
                (_, true) => "cancelled",
                _ => "broken-pipe",
            };
            await RecordStopAsync(mySequence, reason).ConfigureAwait(false);
            Kill();
            return new WorkerExchange(null, output.Take(), DeadlineExpired: expired);
        }

        if (line is null)
        {
            await RecordStopAsync(mySequence, "end-of-stream").ConfigureAwait(false);
            return new WorkerExchange(null, output.Take());
        }

        try
        {
            await output.Completion(mySequence).WaitAsync(TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // stdout の区切りがなくても判定の根拠は専用 pipe のテスト結果に限る。
        }
        catch (OperationCanceledException)
        {
            Kill();
            await RecordStopAsync(mySequence, "cancelled").ConfigureAwait(false);
            return new WorkerExchange(null, output.Take());
        }
        var response = Parse(line);
        if (evidence is not null)
        {
            await evidence.WriteLineAsync(response is null
                ? $"{{\"seq\":{mySequence},\"stop\":\"invalid-response\"}}"
                : $"{{\"seq\":{mySequence},\"response\":{line}}}").ConfigureAwait(false);
        }
        return new WorkerExchange(response, output.Take());
    }

    /// <summary>実際の応答を得られなかった指示の停止理由</summary>
    private Task RecordStopAsync(int seq, string reason) =>
        evidence?.WriteLineAsync($"{{\"seq\":{seq},\"stop\":\"{reason}\"}}") ?? Task.CompletedTask;

    /// <summary>process の即時停止</summary>
    public void Kill()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // HasExited と Kill の間で process が自然終了する競合は無害
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Kill();
        evidence?.Dispose();
        requestWriter.Dispose();
        responseReader.Dispose();
        requestPipe.Dispose();
        responsePipe.Dispose();
        process.Dispose();
    }

    /// <summary>応答一行の解釈。壊れていれば不在</summary>
    private static WorkerResponse? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<WorkerResponse>(line, Serializer);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>stdout / stderr の吸い上げの開始</summary>
    private void StartDraining()
    {
        process.OutputDataReceived += (_, e) => output.OnLine(e.Data);
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }
}
