using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Mutation.Infrastructure.Roslyn;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc の引数から組み立てた compilation とその上での編集の検査</summary>
/// <remarks>
/// 手書きの source だけの compilation と generator を走らせ終えた driver の保持
/// 編集時は手書きの source の木を置き換えて generator をかけ直してから csc と同じ analyzer と抑止器と診断の設定で build を失敗させる診断を探す手順
/// 診断の探し方は CLI の候補の振り分けと同じ <see cref="SourceAdmission"/>
/// generator の出力が変わらない編集で調べるのは編集の及ぶ範囲
/// 出力が変わる編集で調べるのは compilation 全体
/// </remarks>
/// <param name="sources">手書きの source だけの compilation</param>
/// <param name="driver">元の compilation で走らせた generator (generator が無ければ不在)</param>
/// <param name="original">元の compilation に generator の出力を加えたもの</param>
/// <param name="documents">source の絶対 path から文書への対応</param>
/// <param name="admission">元の compilation 上で csc と同じ analyzer と抑止器と診断の設定で行う検査</param>
/// <param name="emitter">元の出力を再現できた出力の手順(再現できなければ不在)</param>
/// <param name="fidelity">元の出力を再現できない理由(再現できれば不在)</param>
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
    private readonly Dictionary<string, SourceText> generated = original
        .SyntaxTrees.Where(tree => !sources.ContainsSyntaxTree(tree))
        .ToDictionary(tree => tree.FilePath, tree => tree.GetText(), StringComparer.Ordinal);

    /// <summary>参照を差し替えて編集を当てた compilation の検査</summary>
    /// <param name="edit">
    /// 文書と置き換え
    /// この compilation の source を編集しなければ不在
    /// </param>
    /// <param name="references">参照の絶対 path から差し替える assembly の内容への対応</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>受け入れた compilation・build を失敗させる診断・調べられない理由のいずれか</returns>
    internal async Task<ProbeRevision> ReviseAsync(
        ProbeEdit? edit,
        IReadOnlyDictionary<string, ImmutableArray<byte>> references,
        CancellationToken cancellation
    )
    {
        var revised =
            references.Count == 0
                ? sources
                : sources.WithReferences(
                    sources.ExternalReferences.Select(reference => Replaced(reference, references))
                );
        if (edit is null)
        {
            return await JudgeAsync(revised, null, cancellation).ConfigureAwait(false);
        }

        if (!documents.TryGetValue(Path.GetFullPath(edit.Document), out var document))
        {
            return ProbeRevision.Undecided("編集した文書が csc の source に無い");
        }

        if (
            !string.Equals(document.Sha256, edit.DocumentSha256, StringComparison.OrdinalIgnoreCase)
        )
        {
            return ProbeRevision.Undecided("文書の内容が、変異を作ったときと違う");
        }

        var text = await document.Tree.GetTextAsync(cancellation).ConfigureAwait(false);
        if (edit.Start < 0 || edit.Length < 0 || edit.Start > text.Length - edit.Length)
        {
            return ProbeRevision.Undecided("編集の範囲が文書の外にある");
        }

        var editedTree = document.Tree.WithChangedText(
            text.WithChanges(new TextChange(new TextSpan(edit.Start, edit.Length), edit.Text))
        );
        return await JudgeAsync(
                revised.ReplaceSyntaxTree(document.Tree, editedTree),
                references.Count == 0 ? (document.Tree, editedTree) : null,
                cancellation
            )
            .ConfigureAwait(false);
    }

    /// <summary>検査が受け入れた compilation の出力</summary>
    /// <param name="compilation">受け入れた compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>出力か出力できない理由</returns>
    internal (ProbeEmission? Emission, string? Failure) Emit(
        CSharpCompilation compilation,
        CancellationToken cancellation
    ) => emitter is null ? (null, fidelity) : emitter.Emit(compilation, cancellation);

    /// <summary>generator をかけ直した compilation の検査</summary>
    /// <param name="revised">手書きの source だけの compilation (参照と source を変更済み)</param>
    /// <param name="edited">
    /// 一つの文書だけが違うときの元の木と編集後の木
    /// 参照も変えたなら不在で調べる範囲は compilation 全体
    /// </param>
    /// <param name="cancellation">取り消しの要求</param>
    private async Task<ProbeRevision> JudgeAsync(
        CSharpCompilation revised,
        (SyntaxTree Before, SyntaxTree After)? edited,
        CancellationToken cancellation
    )
    {
        var (_, compilation, failure) = Generate(driver, revised);
        if (failure is not null)
        {
            return ProbeRevision.Undecided(failure);
        }

        var scoped = edited is { } trees && SameGenerated(compilation, trees.After, cancellation);
        var verdict = scoped
            ? await admission
                .JudgeAsync(edited!.Value.Before, edited.Value.After, cancellation)
                .ConfigureAwait(false)
            : await admission.JudgeWholeAsync(compilation, cancellation).ConfigureAwait(false);
        return verdict switch
        {
            AdmissionVerdict.Undecided undecided => ProbeRevision.Undecided(undecided.Reason),
            AdmissionVerdict.Rejected rejected => new ProbeRevision(
                null,
                null,
                Project(rejected.Diagnostic),
                scoped
            ),
            _ => new ProbeRevision(compilation, null, null, scoped),
        };
    }

    /// <summary>差し替える内容があれば同じ path と設定で内容だけを替えた参照</summary>
    private static MetadataReference Replaced(
        MetadataReference reference,
        IReadOnlyDictionary<string, ImmutableArray<byte>> images
    ) =>
        reference is PortableExecutableReference { FilePath: { } path }
        && images.TryGetValue(path, out var image)
            ? MetadataReference.CreateFromImage(image, reference.Properties, filePath: path)
            : reference;

    /// <summary>応答の書式への写像</summary>
    /// <param name="diagnostic">build を失敗させる診断</param>
    /// <returns>csc の行と同じ位置と本文</returns>
    internal static ProbeDiagnostic Project(Diagnostic diagnostic)
    {
        if (!diagnostic.Location.IsInSource)
        {
            return new ProbeDiagnostic(
                diagnostic.Id,
                null,
                0,
                0,
                diagnostic.GetMessage(CultureInfo.InvariantCulture)
            );
        }

        var span = diagnostic.Location.GetLineSpan();
        return new ProbeDiagnostic(
            diagnostic.Id,
            Path.GetFullPath(span.Path),
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
            diagnostic.GetMessage(CultureInfo.InvariantCulture)
        );
    }

    /// <summary>編集を当てた compilation での generator の出力が元の compilation と同じ文書の組と text かどうかの判定</summary>
    private bool SameGenerated(
        CSharpCompilation edited,
        SyntaxTree editedTree,
        CancellationToken cancellation
    )
    {
        var count = 0;
        foreach (
            var tree in edited.SyntaxTrees.Where(tree =>
                tree != editedTree && !sources.ContainsSyntaxTree(tree)
            )
        )
        {
            count++;
            if (
                !generated.TryGetValue(tree.FilePath, out var before)
                || !before.ContentEquals(tree.GetText(cancellation))
            )
            {
                return false;
            }
        }

        return count == generated.Count;
    }

    /// <summary>generator を走らせた compilation と走らせ終えた driver (generator が失敗すれば理由)</summary>
    /// <param name="driver">走らせる generator (無ければ不在)</param>
    /// <param name="sources">手書きの source だけの compilation</param>
    /// <returns>走らせ終えた driver・生成した source を加えた compilation・失敗の理由</returns>
    private static (
        GeneratorDriver? Driver,
        CSharpCompilation Compilation,
        string? Failure
    ) Generate(GeneratorDriver? driver, CSharpCompilation sources)
    {
        if (driver is null)
        {
            return (null, sources, null);
        }

        var ran = driver.RunGeneratorsAndUpdateCompilation(
            sources,
            out var output,
            out var diagnostics
        );
        var broken = diagnostics.FirstOrDefault(d =>
            d.Severity == DiagnosticSeverity.Error || d.Id is "CS8784" or "CS8785"
        );
        return (
            ran,
            (CSharpCompilation)output,
            broken is null
                ? null
                : $"generator が失敗した: {broken.Id}: {broken.GetMessage(CultureInfo.InvariantCulture)}"
        );
    }
}

/// <summary>compilation の source の文書一つ</summary>
/// <param name="Tree">読み込んだ構文木</param>
/// <param name="Sha256">読み込んだ byte 列の SHA-256 の 16 進小文字</param>
internal sealed record ProbeDocument(SyntaxTree Tree, string Sha256);

/// <summary>入力を変えた compilation の検査の結果</summary>
/// <param name="Compilation">generator の出力を加えた compilation のうち受け入れたもの(受け入れなければ不在)</param>
/// <param name="Failure">調べられなかった理由(調べられれば不在)</param>
/// <param name="Rejection">build を失敗させる診断(無ければ不在)</param>
/// <param name="Scoped">編集の及ぶ範囲だけを調べたか</param>
internal sealed record ProbeRevision(
    CSharpCompilation? Compilation,
    string? Failure,
    ProbeDiagnostic? Rejection,
    bool Scoped
)
{
    /// <summary>調べられなかった結果</summary>
    /// <param name="reason">理由</param>
    /// <returns>理由だけを持つ結果</returns>
    internal static ProbeRevision Undecided(string reason) => new(null, reason, null, false);
}
