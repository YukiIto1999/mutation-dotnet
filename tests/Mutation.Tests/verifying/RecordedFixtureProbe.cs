extern alias compilerProbe;

using System.Security.Cryptography;
using System.Text.Json;
using Mutation.Protocol;
using ProbeLoop = compilerProbe::Mutation.CompilerProbe.ProbeLoop;

namespace Mutation.Tests;

internal sealed partial class RecordedFixture
{
    /// <summary>検査器を開いて出力を求めて一か所の編集を調べた応答</summary>
    /// <param name="find">置き換える text(置き換えるのは最初の出現)</param>
    /// <param name="replacement">挿入する text</param>
    /// <param name="document">編集する文書を示す root からの相対 path(省略時は対象の source)</param>
    public async Task<ProbeResponse> ProbeAsync(
        string find,
        string replacement,
        string? document = null
    )
    {
        var path = document is null ? SubjectSource : Path.Combine(root, document);
        var start = (await File.ReadAllTextAsync(path).ConfigureAwait(false)).IndexOf(
            find,
            StringComparison.Ordinal
        );
        var edit = new ProbeEdit(
            path,
            Convert.ToHexStringLower(
                SHA256.HashData(await File.ReadAllBytesAsync(path).ConfigureAwait(false))
            ),
            start,
            find.Length,
            replacement
        );
        var check = new ProbeRequest(
            Check: new ProbeCheck(edit, Path.Combine(root, "emitted", Guid.NewGuid().ToString("N")))
        );
        using var input = new StringReader(
            string.Join(
                '\n',
                new[] { OpenRequest(), check }.Select(request =>
                    JsonSerializer.Serialize(request, CompilerProbeContract.Json)
                )
            )
        );
        await using var output = new StringWriter();
        await ProbeLoop.RunAsync(input, output, CancellationToken.None).ConfigureAwait(false);
        var responses = output
            .ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line =>
                JsonSerializer.Deserialize<ProbeResponse>(line, CompilerProbeContract.Json)!
            )
            .ToArray();
        return (responses[0].Failure ?? responses[0].Fidelity) is { } broken
            ? throw new InvalidOperationException(broken)
            : responses[1];
    }

    /// <summary>記録した全ての compile・対象・記録の無い利用側で検査器を開く要求</summary>
    /// <returns>開く要求</returns>
    private ProbeRequest OpenRequest() =>
        new(
            Open: new ProbeSetup(
                [
                    .. compiles.Select(compile => new ProbeCompilation(
                        ProjectFile(compile.Name),
                        compile.Arguments,
                        compile.Name == "Consumer" ? DependentObstacle : null,
                        Required.Contains(compile.Name)
                    )),
                ],
                compiles.FindIndex(compile => compile.Name == Target),
                TestOutput,
                Unrecorded is { } project
                    ? [new ProbeUnrecorded(Path.Combine(root, project), [ProjectFile("Subject")])]
                    : []
            )
        );
}
