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
}
