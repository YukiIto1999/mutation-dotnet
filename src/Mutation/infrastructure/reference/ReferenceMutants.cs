using Microsoft.CodeAnalysis.Text;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Reference;

/// <summary>Roslyn の演算子の全候補を、単体の source 編集を持つ候補として列挙する adapter</summary>
public sealed class ReferenceMutants : IReferenceMutants
{
    /// <summary>報告に載せる断片の上限の文字数</summary>
    private const int FragmentLimit = 200;

    /// <inheritdoc />
    public IReadOnlyList<ReferenceMutant> Enumerate(
        CscInvocation sut,
        IReadOnlySet<string> documents,
        IReadOnlyList<string>? operators = null
    )
    {
        var target = TargetCompilationLoader.Load(sut, aggregateCoverageOnly: true);
        var projectDirectory = Path.GetDirectoryName(sut.ProjectFile)!;
        return
        [
            .. ReferenceCandidates
                .Enumerate(target, documents, projectDirectory, operators)
                .Select(ToMutant),
        ];
    }

    /// <summary>Roslyn の候補から基準経路の候補への写像</summary>
    /// <param name="candidate">演算子の候補と編集</param>
    /// <returns>基準経路の候補</returns>
    public static ReferenceMutant ToMutant(ReferenceCandidate candidate)
    {
        var report = candidate.Candidate.ReportTarget;
        var text = candidate.Document.Tree.GetText();
        var edit = candidate.Rendering switch
        {
            SourceRendering.Rendered rendered => new ReferenceEdit(
                ToPatch(rendered.Patch, text),
                null
            ),
            SourceRendering.Unrepresentable unrepresentable => new ReferenceEdit(
                null,
                unrepresentable.Reason
            ),
        };
        return new ReferenceMutant(
            candidate.Key,
            candidate.Candidate.OperatorName,
            candidate.Document.RelativePath,
            Path.GetFullPath(candidate.Document.Tree.FilePath),
            candidate.Document.Sha256,
            Lines(report.GetLocation().GetLineSpan().Span),
            Fragment(report.ToString()),
            Fragment(candidate.Candidate.ReplacementText),
            candidate.SchemataExclusion,
            edit
        );
    }

    /// <summary>元の文書と変異後の文書での行と桁を持つ置換</summary>
    private static ReferencePatch ToPatch(SourcePatch patch, SourceText text)
    {
        var original = text.Lines.GetLinePositionSpan(new TextSpan(patch.Start, patch.Length));
        var inserted = SourceText.From(patch.Text).Lines;
        var lastLine = inserted[^1];
        var endLine = original.Start.Line + inserted.Count - 1;
        var endCharacter =
            inserted.Count == 1
                ? original.Start.Character + lastLine.End
                : lastLine.End - lastLine.Start;
        return new ReferencePatch(
            patch.Start,
            patch.Length,
            patch.Text,
            patch.Sha256,
            Lines(original),
            new SourceSpan(
                original.Start.Line + 1,
                original.Start.Character + 1,
                endLine + 1,
                endCharacter + 1
            )
        );
    }

    /// <summary>0 始まりの行と桁から 1 始まりの範囲への写像</summary>
    private static SourceSpan Lines(LinePositionSpan span) =>
        new(
            span.Start.Line + 1,
            span.Start.Character + 1,
            span.End.Line + 1,
            span.End.Character + 1
        );

    /// <summary>報告用に上限で切った断片</summary>
    private static string Fragment(string text) =>
        text.Length <= FragmentLimit ? text : text[..FragmentLimit];
}
