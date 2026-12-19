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
            sourceEdit = mutant.SourceEdit is { } patch ? new { start = patch.Start, length = patch.Length, text = patch.Text } : null,
            verdict = new { status = "CompileError", stage = Application.IReferenceBuilds.ProbeStage, detail },
        };
        return Write(outputDirectory, "probe.json", report);
    }

    /// <summary>差し替えの記録の schema の名前と版</summary>
    public const string SwapSchema = "mutation-assembly-swap/1";

    /// <inheritdoc />
    public string WriteSwap(string outputDirectory, Mutant mutant, CompiledAssembly assembly, NativeTestRun run, ReferenceVerdict verdict)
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
            assembly = new { path = assembly.Assembly, symbols = assembly.Symbols, referenceUnchanged = assembly.ReferenceUnchanged },
            mutant = Run(run),
            verdict = Verdict(verdict),
        };
        return Write(outputDirectory, "result.json", report);
    }
}
