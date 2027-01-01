using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>
/// 一行ずつの要求への応答
/// 最初の要求で compilation を開き以後の要求で編集を一件ずつ調べる処理
/// </summary>
internal static class ProbeLoop
{
    /// <summary>入力の終わりまでの要求への応答</summary>
    /// <param name="input">一行に一つの要求</param>
    /// <param name="output">一行に一つの応答の書き出し先</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>終了コード</returns>
    internal static async Task<int> RunAsync(
        TextReader input,
        TextWriter output,
        CancellationToken cancellation
    )
    {
        ProbeBuild? build = null;
        while (await input.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
        {
            ProbeResponse response;
            try
            {
                var request =
                    JsonSerializer.Deserialize<ProbeRequest>(line, CompilerProbeContract.Json)
                    ?? throw new JsonException("空の要求");
                (build, response) = await AnswerAsync(build, request, cancellation)
                    .ConfigureAwait(false);
            }
            catch (Exception failure)
                when (failure is not OutOfMemoryException and not OperationCanceledException)
            {
                response = new ProbeResponse($"{failure.GetType().Name}: {failure.Message}");
            }

            await output
                .WriteLineAsync(
                    JsonSerializer.Serialize(response, CompilerProbeContract.Json).AsMemory(),
                    cancellation
                )
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>一つの要求への応答と開いた後の build</summary>
    private static async Task<(ProbeBuild? Build, ProbeResponse Response)> AnswerAsync(
        ProbeBuild? build,
        ProbeRequest request,
        CancellationToken cancellation
    )
    {
        return (build, request) switch
        {
            (null, { Open: { } setup }) => await ProbeBuild
                .OpenAsync(setup, cancellation)
                .ConfigureAwait(false),
            ({ } open, { Check: { } check }) => (
                open,
                await open.CheckAsync(check, cancellation).ConfigureAwait(false)
            ),
            _ => (build, new ProbeResponse("最初の要求は build を開き、以後の要求は編集を調べる")),
        };
    }
}
