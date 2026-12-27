using System.Security.Cryptography;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceReports
{
    /// <summary>compile の検査器の記録の schema の名前と版</summary>
    public const string ProbeSchema = "mutation-compiler-probe/1";

    /// <inheritdoc />
    public string WriteProbe(string outputDirectory, Mutant mutant, string detail)
    {
        var report = new
        {
            schema = ProbeSchema,
            key = mutant.ReferenceKey,
            @operator = mutant.OperatorName,
            document = mutant.FilePath,
            documentSha256 = mutant.SourceDocumentSha256,
            span = Span(mutant.Span),
            original = mutant.Original,
            replacement = mutant.Replacement,
            sourceEdit = mutant.SourceEdit is { } patch
                ? new
                {
                    start = patch.Start,
                    length = patch.Length,
                    text = patch.Text,
                }
                : null,
            verdict = new
            {
                status = "CompileError",
                stage = Application.IReferenceBuilds.ProbeStage,
                detail,
            },
        };
        return Write(outputDirectory, "probe.json", report);
    }

    /// <summary>差し替えの記録の schema の名前と版</summary>
    public const string SwapSchema = "mutation-assembly-swap/2";

    /// <inheritdoc />
    public string WriteSwap(
        string outputDirectory,
        Mutant mutant,
        IReadOnlyList<CompiledAssembly> assemblies,
        NativeTestRun run,
        ReferenceVerdict verdict
    )
    {
        var report = new
        {
            schema = SwapSchema,
            key = mutant.ReferenceKey,
            @operator = mutant.OperatorName,
            document = mutant.FilePath,
            span = Span(mutant.Span),
            original = mutant.Original,
            replacement = mutant.Replacement,
            assemblies = assemblies.Select(assembly => new
            {
                name = Path.GetFileName(assembly.Assembly),
                sha256 = Digest(assembly.Assembly),
                deployed = assembly.Deployed,
            }),
            mutant = Run(run),
            verdict = Verdict(verdict),
        };
        return Write(outputDirectory, "result.json", report);
    }

    /// <summary>file の内容の SHA-256 の 16 進小文字</summary>
    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
