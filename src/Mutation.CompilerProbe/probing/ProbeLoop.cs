using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>一行ずつの要求への応答。最初の要求で compilation を開き、以後の要求で編集を一件ずつ調べる</summary>
internal static class ProbeLoop
{
    /// <summary>入力の終わりまでの要求への応答</summary>
    /// <param name="input">一行に一つの要求</param>
    /// <param name="output">一行に一つの応答の書き出し先</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>終了コード</returns>
    internal static async Task<int> RunAsync(TextReader input, TextWriter output, CancellationToken cancellation)
    {
        ProbeSession? session = null;
        while (await input.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
        {
            ProbeResponse response;
            try
            {
                var request = JsonSerializer.Deserialize<ProbeRequest>(line, CompilerProbeContract.Json)
                    ?? throw new JsonException("空の要求");
                (session, response) = await AnswerAsync(session, request, cancellation).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not OutOfMemoryException and not OperationCanceledException)
            {
                response = new ProbeResponse($"{failure.GetType().Name}: {failure.Message}");
            }

            await output.WriteLineAsync(JsonSerializer.Serialize(response, CompilerProbeContract.Json).AsMemory(), cancellation).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>一つの要求への応答と、開いた後の compilation</summary>
    private static async Task<(ProbeSession? Session, ProbeResponse Response)> AnswerAsync(ProbeSession? session, ProbeRequest request, CancellationToken cancellation)
    {
        if (request.Edit is { } edit)
        {
            return session is null
                ? (null, new ProbeResponse("compilation を開く前に編集を調べる要求が来た"))
                : (session, await session.CheckAsync(edit, request.Emit, cancellation).ConfigureAwait(false));
        }

        if (session is not null || request.Directory is not { } directory || request.Arguments is not { } arguments)
        {
            return (session, new ProbeResponse("compilation を開く要求は最初の一度だけで、作業 directory と引数を伴う"));
        }

        return await ProbeSession.OpenAsync(directory, arguments, cancellation).ConfigureAwait(false);
    }
}
