using System.Text.Json;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>一行ずつの要求への応答。最初の要求で compilation を開き、以後の要求で編集を一件ずつ調べる</summary>
internal static class ProbeLoop
{
    /// <summary>入力の終わりまでの要求への応答</summary>
    /// <param name="input">一行に一つの要求</param>
    /// <param name="output">一行に一つの応答の書き出し先</param>
    /// <returns>終了コード</returns>
    internal static int Run(TextReader input, TextWriter output)
    {
        ProbeSession? session = null;
        while (input.ReadLine() is { } line)
        {
            ProbeResponse response;
            try
            {
                var request = JsonSerializer.Deserialize<ProbeRequest>(line, CompilerProbeContract.Json)
                    ?? throw new JsonException("空の要求");
                (session, response) = Answer(session, request);
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                response = new ProbeResponse($"{failure.GetType().Name}: {failure.Message}");
            }

            output.WriteLine(JsonSerializer.Serialize(response, CompilerProbeContract.Json));
        }

        return 0;
    }

    /// <summary>一つの要求への応答と、開いた後の compilation</summary>
    private static (ProbeSession? Session, ProbeResponse Response) Answer(ProbeSession? session, ProbeRequest request)
    {
        if (request.Edit is { } edit)
        {
            return session is null
                ? (null, new ProbeResponse("compilation を開く前に編集を調べる要求が来た"))
                : (session, session.Check(edit));
        }

        if (session is not null || request.Directory is not { } directory || request.Arguments is not { } arguments)
        {
            return (session, new ProbeResponse("compilation を開く要求は最初の一度だけで、作業 directory と引数を伴う"));
        }

        return ProbeSession.Open(directory, arguments);
    }
}
