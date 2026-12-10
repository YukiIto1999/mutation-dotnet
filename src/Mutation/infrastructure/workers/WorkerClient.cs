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

    /// <summary>要求の pipe を閉じてから worker が自分で終わるのを待つ上限。過ぎたら殺す</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(5);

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
        // SIGKILL で止めた .NET の process は $TMPDIR の診断の socket と debugger の pipe を消さずに残す。
        // 時間切れと取り消しでは殺すしかないため、worker と子孫には作らせない。親の環境が値を決めていればそれに従う
        startInfo.Environment.TryAdd("DOTNET_EnableDiagnostics_IPC", "0");
        startInfo.Environment.TryAdd("DOTNET_EnableDiagnostics_Debugger", "0");
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo };
        process.Start();

        requestPipe.DisposeLocalCopyOfClientHandle();
        responsePipe.DisposeLocalCopyOfClientHandle();
        var client = new WorkerClient(process, requestPipe, responsePipe);
        client.StartDraining();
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
        try
        {
            await requestWriter.WriteLineAsync(JsonSerializer.Serialize(request, Serializer)).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return new WorkerExchange(null, output.Take());
        }

        var readTask = responseReader.ReadLineAsync(CancellationToken.None).AsTask();
        var finished = await Task.WhenAny(readTask, Task.Delay(timeout, cancellation)).ConfigureAwait(false);
        if (finished != readTask)
        {
            Kill();
            return new WorkerExchange(null, output.Take(), DeadlineExpired: !cancellation.IsCancellationRequested);
        }

        var line = await readTask.ConfigureAwait(false);
        if (line is null)
        {
            return new WorkerExchange(null, output.Take());
        }

        await Task.WhenAny(output.Completion(mySequence), Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false);
        var response = Parse(line);
        return new WorkerExchange(response, output.Take());
    }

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
        Stop();
        responseReader.Dispose();
        requestPipe.Dispose();
        responsePipe.Dispose();
        process.Dispose();
    }

    /// <summary>worker の停止と要求の書き込み口の解放</summary>
    /// <remarks>
    /// SIGKILL で止めた worker では、テストのコードが ProcessExit などに置いた後始末が走らない。
    /// 子 process を持たない worker は要求の pipe の EOF で自分で終わらせ、猶予のうちに終わらなければ殺す。
    /// 子 process を持つか数えられない worker は、子孫を残さないよう木ごと殺す
    /// </remarks>
    private void Stop()
    {
        var selfExit = !process.HasExited && HasChildren(process.Id) is false;
        if (!selfExit)
        {
            Kill();
        }

        try
        {
            requestWriter.Dispose();
        }
        catch (IOException)
        {
            // 止まった worker の pipe の切断は無害
        }

        if (selfExit && !process.WaitForExit(ExitGrace))
        {
            Kill();
        }
    }

    /// <summary>process が子 process を持つか。/proc で数えられない環境では不在</summary>
    private static bool? HasChildren(int processId)
    {
        try
        {
            return Directory.EnumerateDirectories($"/proc/{processId}/task")
                .Any(task => File.ReadAllText(Path.Join(task, "children")).Length > 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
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
