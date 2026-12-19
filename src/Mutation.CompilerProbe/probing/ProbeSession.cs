using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Mutation.Infrastructure.Roslyn;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc の引数から組み立てた compilation と、その上での編集の検査</summary>
/// <remarks>
/// 手書きの source だけの compilation と、generator を走らせ終えた driver を持つ。
/// 編集は手書きの source の木を置き換え、generator をかけ直してから、csc と同じ analyzer と抑止器と診断の設定で build を失敗させる診断を探す。
/// 診断の探し方は CLI の候補の振り分けと同じ <see cref="SourceAdmission"/> で、generator の出力が変わらない編集は編集の及ぶ範囲を、
/// 変わる編集は compilation 全体を調べる
/// </remarks>
/// <param name="sources">手書きの source だけの compilation</param>
/// <param name="driver">元の compilation で走らせた generator。generator が無ければ不在</param>
/// <param name="original">元の compilation に generator の出力を加えたもの</param>
/// <param name="documents">source の絶対 path から文書への対応</param>
/// <param name="admission">元の compilation の上の、csc と同じ analyzer と抑止器と診断の設定による検査</param>
/// <param name="emitter">元の出力を再現できた出力の手順。再現できなければ不在</param>
/// <param name="fidelity">元の出力を再現できない理由。再現できれば不在</param>
internal sealed partial class ProbeSession(
    CSharpCompilation sources,
    GeneratorDriver? driver,
    CSharpCompilation original,
    IReadOnlyDictionary<string, ProbeDocument> documents,
    SourceAdmission admission,
    ProbeEmitter? emitter,
    string? fidelity
)
{
    /// <summary>元の compilation の generator が生成した文書の path から text への対応</summary>
    private readonly Dictionary<string, SourceText> generated = original.SyntaxTrees.Where(tree => !sources.ContainsSyntaxTree(tree))
        .ToDictionary(tree => tree.FilePath, tree => tree.GetText(), StringComparer.Ordinal);

    /// <summary>一か所の編集を当てた compilation の error と、受け入れたときの出力</summary>
    /// <param name="edit">文書と置き換え</param>
    /// <param name="emit">受け入れたときに出力を書く directory。書かなければ不在</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>抑止されない error と調べた範囲と出力。調べられなければ理由</returns>
    internal async Task<ProbeResponse> CheckAsync(ProbeEdit edit, string? emit, CancellationToken cancellation)
    {
        if (!documents.TryGetValue(Path.GetFullPath(edit.Document), out var document))
        {
            return new ProbeResponse("編集した文書が csc の source に無い");
        }

        if (!string.Equals(document.Sha256, edit.DocumentSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new ProbeResponse("文書の内容が、変異を作ったときと違う");
        }

        var text = await document.Tree.GetTextAsync(cancellation).ConfigureAwait(false);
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

        var scoped = SameGenerated(edited, editedTree, cancellation);
        var verdict = scoped
            ? await admission.JudgeAsync(document.Tree, editedTree, cancellation).ConfigureAwait(false)
            : await admission.JudgeWholeAsync(edited, cancellation).ConfigureAwait(false);
        var scope = scoped ? "edit" : "compilation";
        switch (verdict)
        {
            case AdmissionVerdict.Undecided undecided:
                return new ProbeResponse(undecided.Reason);
            case AdmissionVerdict.Rejected rejected:
                return new ProbeResponse(null, Errors: [Project(rejected.Diagnostic)], Scope: scope);
        }

        if (emit is null)
        {
            return new ProbeResponse(null, Errors: [], Scope: scope);
        }

        if (emitter is null)
        {
            return new ProbeResponse(null, Errors: [], Scope: scope, EmitFailure: fidelity);
        }

        var (emission, emitFailure) = emitter.Write(edited, emit, cancellation);
        return new ProbeResponse(null, Errors: [], Scope: scope, Emission: emission, EmitFailure: emitFailure);
    }

    /// <summary>応答の書式への写像</summary>
    /// <param name="diagnostic">build を失敗させる診断</param>
    /// <returns>csc の行と同じ位置と本文</returns>
    internal static ProbeDiagnostic Project(Diagnostic diagnostic)
    {
        if (!diagnostic.Location.IsInSource)
        {
            return new ProbeDiagnostic(diagnostic.Id, null, 0, 0, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        var span = diagnostic.Location.GetLineSpan();
        return new ProbeDiagnostic(diagnostic.Id, Path.GetFullPath(span.Path), span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    /// <summary>編集を当てた compilation の generator の出力が、元の compilation と同じ文書の組と text か</summary>
    private bool SameGenerated(CSharpCompilation edited, SyntaxTree editedTree, CancellationToken cancellation)
    {
        var count = 0;
        foreach (var tree in edited.SyntaxTrees.Where(tree => tree != editedTree && !sources.ContainsSyntaxTree(tree)))
        {
            count++;
            if (!generated.TryGetValue(tree.FilePath, out var before) || !before.ContentEquals(tree.GetText(cancellation)))
            {
                return false;
            }
        }

        return count == generated.Count;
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
}

/// <summary>compilation の source の文書一つ</summary>
/// <param name="Tree">読み込んだ構文木</param>
/// <param name="Sha256">読み込んだ byte 列の SHA-256 の 16 進小文字</param>
internal sealed record ProbeDocument(SyntaxTree Tree, string Sha256);
