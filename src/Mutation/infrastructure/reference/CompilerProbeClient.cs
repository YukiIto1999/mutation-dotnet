using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Mutation.Infrastructure.Dotnet;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

/// <summary>compiler の検査器の process 一つと、一行ずつの要求と応答</summary>
/// <remarks>応答を期限までに受け取れなければ process を止め、以後の要求には答えない</remarks>
internal sealed class CompilerProbeClient : IDisposable
{
    /// <summary>失敗の説明に残す標準エラーの末尾の文字数</summary>
    private const int TailLength = 2000;

    /// <summary>入力を閉じてから終わりを待つ時間</summary>
    private static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(5);

    /// <summary>検査器の process</summary>
    private readonly Process process;

    /// <summary>標準エラーの末尾</summary>
    private readonly StringBuilder errors = new();

    /// <summary>止めた後か</summary>
    private bool stopped;

    /// <summary>起動した process との対話の構築</summary>
    private CompilerProbeClient(Process process)
    {
        this.process = process;
        process.ErrorDataReceived += (_, line) =>
        {
            lock (errors)
            {
                errors.AppendLine(line.Data);
                if (errors.Length > TailLength * 2)
                {
                    errors.Remove(0, errors.Length - TailLength);
                }
            }
        };
        process.BeginErrorReadLine();
    }

    /// <summary>検査器の起動</summary>
    /// <remarks>
    /// Roslyn と、csc が読む analyzer と generator は、csc を動かした runtime 向けに作られている。csc の求める runtime が検査器自身の runtime より新しければ、csc の設定で起動する。
    /// csc の設定は server GC を選ぶ。検査器は要求を一件ずつ処理するので、core ごとの heap を持たせない
    /// </remarks>
    /// <param name="probe">検査器の assembly の絶対 path</param>
    /// <param name="compiler">記録された csc の dll の絶対 path。同じ directory の Roslyn を読み込ませる</param>
    /// <returns>起動した検査器。起動できなければ不在</returns>
    internal static CompilerProbeClient? Start(string probe, string compiler)
    {
        var start = new ProcessStartInfo(DotnetHost.Resolve())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(RuntimeConfigs.Newer(Path.ChangeExtension(probe, ".runtimeconfig.json"), Path.ChangeExtension(compiler, ".runtimeconfig.json")));
        start.ArgumentList.Add(probe);
        start.ArgumentList.Add(Path.GetDirectoryName(compiler)!);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment.TryAdd("DOTNET_gcServer", "0");
        RuntimeFiles.Suppress(start);
        try
        {
            return Process.Start(start) is { } process ? new CompilerProbeClient(process) : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>要求一件の送信と応答の受信</summary>
    /// <param name="request">要求</param>
    /// <param name="timeout">応答を待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>応答。受け取れなければ理由を持つ応答</returns>
    internal async Task<ProbeResponse> SendAsync(ProbeRequest request, TimeSpan timeout, CancellationToken cancellation)
    {
        if (stopped)
        {
            return new ProbeResponse("検査器は前の要求で止めた");
        }

        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, CompilerProbeContract.Json).AsMemory(), cancellation).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellation).ConfigureAwait(false);
            var line = await process.StandardOutput.ReadLineAsync(cancellation).AsTask().WaitAsync(timeout, cancellation).ConfigureAwait(false);
            return line is null
                ? Stop($"検査器が応答せずに終わった: {Tail()}")
                : JsonSerializer.Deserialize<ProbeResponse>(line, CompilerProbeContract.Json) ?? Stop("検査器の応答が空");
        }
        catch (TimeoutException)
        {
            return Stop("検査器が期限までに応答しない");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return Stop("取り消しを受けた");
        }
        catch (Exception failure) when (failure is IOException or JsonException or InvalidOperationException)
        {
            return Stop($"検査器と通信できない: {failure.Message} {Tail()}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!stopped)
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // 既に終わった process の入力は閉じられない
            }

            if (!process.WaitForExit(ExitGrace))
            {
                Kill();
            }
        }

        process.Dispose();
    }

    /// <summary>process を止め、以後の要求を断る応答</summary>
    private ProbeResponse Stop(string reason)
    {
        Kill();
        stopped = true;
        return new ProbeResponse(reason);
    }

    /// <summary>process の木の停止。既に終わっていれば何もしない</summary>
    private void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 既に終わっている
        }
    }

    /// <summary>標準エラーの末尾</summary>
    private string Tail()
    {
        lock (errors)
        {
            var text = errors.ToString();
            return text.Length <= TailLength ? text : text[^TailLength..];
        }
    }
}
