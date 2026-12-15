using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc の引数から組み立てた compilation と、その上での編集した文書の検査</summary>
/// <remarks>
/// 手書きの source だけの compilation と、generator を走らせ終えた driver を持つ。
/// 編集は手書きの source の木を置き換え、generator をかけ直してから、編集した文書の semantic model の診断を読む。
/// analyzer は走らせないので、答えるのは compiler が文書に出す Error だけ
/// </remarks>
/// <param name="sources">手書きの source だけの compilation</param>
/// <param name="driver">元の compilation で走らせた generator。generator が無ければ不在</param>
/// <param name="original">元の compilation に generator の出力を加えたもの</param>
/// <param name="documents">source の絶対 path から文書への対応</param>
/// <param name="mentioned">元の compilation の source の本文に現れる compiler の診断の ID</param>
internal sealed partial class ProbeSession(
    CSharpCompilation sources,
    GeneratorDriver? driver,
    CSharpCompilation original,
    IReadOnlyDictionary<string, ProbeDocument> documents,
    IReadOnlySet<string> mentioned
)
{
    /// <summary>編集前の文書ごとの Error</summary>
    private readonly Dictionary<SyntaxTree, ProbeDiagnostic[]> originalErrors = [];

    /// <summary>一か所の編集を当てた compilation での、編集した文書の Error</summary>
    /// <param name="edit">文書と置き換え</param>
    /// <returns>編集前後の文書の Error と、本文に現れる ID。調べられなければ理由</returns>
    internal ProbeResponse Check(ProbeEdit edit)
    {
        if (!documents.TryGetValue(Path.GetFullPath(edit.Document), out var document))
        {
            return new ProbeResponse("編集した文書が csc の source に無い");
        }

        if (!string.Equals(document.Sha256, edit.DocumentSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new ProbeResponse("文書の内容が、変異を作ったときと違う");
        }

        var text = document.Tree.GetText();
        if (edit.Start < 0 || edit.Length < 0 || edit.Start > text.Length - edit.Length)
        {
            return new ProbeResponse("編集の範囲が文書の外にある");
        }

        var editedTree = document.Tree.WithChangedText(text.WithChanges(new TextChange(new TextSpan(edit.Start, edit.Length), edit.Text)));
        var (_, edited, failure) = Generate(driver, sources.ReplaceSyntaxTree(document.Tree, editedTree));
        if (failure is not null)
        {
            return new ProbeResponse(failure);
        }

        var errors = Errors(edited, editedTree);
        var local = edited.SyntaxTrees.Where(tree => tree == editedTree || !sources.ContainsSyntaxTree(tree))
            .SelectMany(tree => CompilerIds(tree.GetText()))
            .ToHashSet(StringComparer.Ordinal);
        var named = errors.Select(error => error.Id).Where(id => mentioned.Contains(id) || local.Contains(id)).Distinct(StringComparer.Ordinal).ToArray();
        return new ProbeResponse(null, Original: OriginalErrors(document.Tree), Edited: errors, Mentioned: named);
    }

    /// <summary>編集前の文書の Error。文書ごとに一度だけ求める</summary>
    private ProbeDiagnostic[] OriginalErrors(SyntaxTree tree)
    {
        if (!originalErrors.TryGetValue(tree, out var errors))
        {
            originalErrors[tree] = errors = Errors(original, tree);
        }

        return errors;
    }

    /// <summary>generator を走らせた compilation と、走らせ終えた driver。generator が失敗すれば理由</summary>
    /// <param name="driver">走らせる generator。無ければ不在</param>
    /// <param name="sources">手書きの source だけの compilation</param>
    /// <returns>走らせ終えた driver、生成した source を加えた compilation、失敗の理由</returns>
    private static (GeneratorDriver? Driver, CSharpCompilation Compilation, string? Failure) Generate(GeneratorDriver? driver, CSharpCompilation sources)
    {
        if (driver is null)
        {
            return (null, sources, null);
        }

        var ran = driver.RunGeneratorsAndUpdateCompilation(sources, out var output, out var diagnostics);
        var broken = diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error || d.Id is "CS8784" or "CS8785");
        return (ran, (CSharpCompilation)output, broken is null ? null : $"generator が失敗した: {broken.Id}: {broken.GetMessage(CultureInfo.InvariantCulture)}");
    }

    /// <summary>文書の semantic model の、抑止されない Error</summary>
    private static ProbeDiagnostic[] Errors(CSharpCompilation compilation, SyntaxTree tree) =>
        compilation.GetSemanticModel(tree).GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.IsSuppressed)
            .Select(d =>
            {
                var start = d.Location.GetLineSpan().StartLinePosition;
                return new ProbeDiagnostic(d.Id, start.Line + 1, start.Character + 1, d.GetMessage(CultureInfo.InvariantCulture),
                    d.DefaultSeverity == DiagnosticSeverity.Error);
            })
            .ToArray();

    /// <summary>本文に現れる compiler の診断の ID</summary>
    private static IEnumerable<string> CompilerIds(SourceText text) =>
        CompilerId().Matches(text.ToString()).Select(match => match.Value);

    /// <summary>compiler の診断の ID の形</summary>
    [GeneratedRegex(@"\bCS[0-9]{4,5}\b")]
    private static partial Regex CompilerId();
}

/// <summary>compilation の source の文書一つ</summary>
/// <param name="Tree">読み込んだ構文木</param>
/// <param name="Sha256">読み込んだ byte 列の SHA-256 の 16 進小文字</param>
internal sealed record ProbeDocument(SyntaxTree Tree, string Sha256);
