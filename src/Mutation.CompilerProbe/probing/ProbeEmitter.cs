using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>csc と同じ引数での compilation の出力。元の出力の再現の確認と、編集を当てた compilation の出力</summary>
/// <remarks>
/// csc の出力の手順に倣い、出力名と pdb の path、既定の Win32 資源、manifest 資源、source link、埋め込む text を引数から決める。
/// 元の compilation の出力が記録された出力の file と byte 単位で一致したときだけ、編集を当てた compilation の出力を書く
/// </remarks>
internal sealed class ProbeEmitter
{
    /// <summary>記録された csc の引数</summary>
    private readonly CSharpCommandLineArguments parsed;

    /// <summary>csc と同じ出力名と pdb の path を持つ出力の設定</summary>
    private readonly EmitOptions options;

    /// <summary>元の compilation の出力</summary>
    private readonly ProbeImages original;

    /// <summary>元の compilation の、method の本体を除いた形</summary>
    private readonly Lazy<byte[]?> surface;

    /// <summary>元の出力を持つ出力の手順の構築</summary>
    private ProbeEmitter(
        CSharpCommandLineArguments parsed,
        EmitOptions options,
        CSharpCompilation compilation,
        ProbeImages original
    )
    {
        this.parsed = parsed;
        this.options = options;
        this.original = original;
        surface = new Lazy<byte[]?>(() => Surface(compilation, CancellationToken.None));
    }

    /// <summary>元の compilation の出力と記録された出力の照合</summary>
    /// <param name="parsed">記録された csc の引数</param>
    /// <param name="original">元の compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>出力の手順と、一致しない理由。一致すれば理由は不在で、一致しなければ手順は不在</returns>
    internal static (ProbeEmitter? Emitter, string? Mismatch) Open(
        CSharpCommandLineArguments parsed,
        CSharpCompilation original,
        CancellationToken cancellation
    )
    {
        if (parsed.OutputFileName is null || parsed.EmitOptions.EmitMetadataOnly)
        {
            return (null, "csc の引数が出力の file 名を持たないか、参照 assembly だけを書く");
        }

        // 参照 assembly を常に書くので、csc が `/refout` を受けたときと同じく private member を参照 assembly に含めない
        var assembly = Path.Combine(parsed.OutputDirectory, parsed.OutputFileName);
        var options = parsed
            .EmitOptions.WithOutputNameOverride(parsed.OutputFileName)
            .WithPdbFilePath(
                PathMapped(parsed.PdbPath ?? Path.ChangeExtension(assembly, ".pdb"), parsed.PathMap)
            )
            .WithIncludePrivateMembers(false);
        var (images, failure) = Emit(parsed, options, original, cancellation);
        if (images is null)
        {
            return (null, $"元の compilation を出力できない: {failure}");
        }

        if (!Recorded(assembly, images.Assembly))
        {
            return (null, $"元の compilation の出力が記録された出力 '{assembly}' と一致しない");
        }

        return parsed.OutputRefFilePath is { } reference && !Recorded(reference, images.Reference)
            ? (
                null,
                $"元の compilation の参照 assembly が記録された出力 '{reference}' と一致しない"
            )
            : (new ProbeEmitter(parsed, options, original, images), null);
    }

    /// <summary>入力を変えた compilation の出力</summary>
    /// <param name="compilation">編集を当てたか、参照を差し替えた compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>出力か、出力できない理由</returns>
    internal (ProbeEmission? Emission, string? Failure) Emit(
        CSharpCompilation compilation,
        CancellationToken cancellation
    )
    {
        var (images, failure) = Emit(parsed, options, compilation, cancellation);
        return images is null
            ? (null, failure)
            : (
                new ProbeEmission(
                    images,
                    original,
                    () =>
                        surface.Value is not { } before
                        || Surface(compilation, cancellation) is not { } after
                        || !before.AsSpan().SequenceEqual(after)
                ),
                null
            );
    }

    /// <summary>method の本体を除き、private な宣言を残した assembly の byte 列。出力できなければ不在</summary>
    private static byte[]? Surface(CSharpCompilation compilation, CancellationToken cancellation)
    {
        using var image = new MemoryStream();
        return Unescalated(compilation)
            .Emit(
                image,
                options: new EmitOptions(metadataOnly: true),
                cancellationToken: cancellation
            )
            .Success
            ? image.ToArray()
            : null;
    }

    /// <summary>記録された出力の file が、出力した byte 列と一致するか</summary>
    private static bool Recorded(string path, ImmutableArray<byte> content) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content.AsSpan());

    /// <summary>csc と同じ資源と設定での出力</summary>
    /// <remarks>
    /// build を失敗させる診断は、抑止器を含めて検査が判定済みである。csc は抑止器が抑止した警告を Error に上げずに出力するが、
    /// <see cref="Compilation.Emit(Stream, Stream?, Stream?, Stream?, IEnumerable{ResourceDescription}?, EmitOptions?, IMethodSymbol?, Stream?, IEnumerable{EmbeddedText}?, Stream?, CancellationToken)"/>
    /// は抑止器を走らせないので、警告を Error に上げない設定で出力する。診断の重さは出力の byte 列に入らない
    /// </remarks>
    private static (ProbeImages? Images, string? Failure) Emit(
        CSharpCommandLineArguments parsed,
        EmitOptions options,
        CSharpCompilation compilation,
        CancellationToken cancellation
    )
    {
        using var assembly = new MemoryStream();
        using var reference = new MemoryStream();
        using var symbols = parsed.EmitPdbFile ? new MemoryStream() : null;
        using var win32 = Win32Resources(parsed, compilation);
        using var sourceLink = parsed.SourceLink is { } link ? File.OpenRead(link) : null;
        var result = Unescalated(compilation)
            .Emit(
                assembly,
                symbols,
                xmlDocumentationStream: null,
                win32,
                parsed.ManifestResources,
                options,
                debugEntryPoint: null,
                sourceLink,
                EmbeddedTexts(parsed, compilation),
                reference,
                cancellation
            );
        ImmutableArray<byte>? pdb = symbols is null ? null : Written(symbols);
        return result.Success
            ? (new ProbeImages(Written(assembly), Written(reference), pdb), null)
            : (
                null,
                string.Join(
                    "; ",
                    result
                        .Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Take(3)
                        .Select(d => $"{d.Id}: {d.GetMessage(CultureInfo.InvariantCulture)}")
                )
            );
    }

    /// <summary>書き終えた stream の byte 列</summary>
    private static ImmutableArray<byte> Written(MemoryStream stream) =>
        ImmutableCollectionsMarshal.AsImmutableArray(stream.ToArray());

    /// <summary>警告を Error に上げる設定を、全体の設定と診断ごとの設定と文書ごとの設定から外した compilation</summary>
    private static CSharpCompilation Unescalated(CSharpCompilation compilation)
    {
        var options = compilation.Options;
        return compilation.WithOptions(
            options
                .WithGeneralDiagnosticOption(
                    options.GeneralDiagnosticOption == ReportDiagnostic.Error
                        ? ReportDiagnostic.Default
                        : options.GeneralDiagnosticOption
                )
                .WithSpecificDiagnosticOptions(
                    options.SpecificDiagnosticOptions.Select(pair =>
                        KeyValuePair.Create(pair.Key, Unescalated(pair.Value))
                    )
                )
                .WithSyntaxTreeOptionsProvider(
                    options.SyntaxTreeOptionsProvider is { } provider
                        ? new UnescalatedTreeOptions(provider)
                        : null
                )
        );
    }

    /// <summary>Error を Warning に下げた診断の重さ</summary>
    private static ReportDiagnostic Unescalated(ReportDiagnostic report) =>
        report == ReportDiagnostic.Error ? ReportDiagnostic.Warn : report;

    /// <summary>文書ごとの診断の設定から Error を Warning に下げた設定。生成された code かの判定はそのまま使う</summary>
    /// <param name="inner">元の文書ごとの設定</param>
    private sealed class UnescalatedTreeOptions(SyntaxTreeOptionsProvider inner)
        : SyntaxTreeOptionsProvider
    {
        /// <inheritdoc/>
        public override GeneratedKind IsGenerated(
            SyntaxTree tree,
            CancellationToken cancellationToken
        ) => inner.IsGenerated(tree, cancellationToken);

        /// <inheritdoc/>
        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity
        )
        {
            var found = inner.TryGetDiagnosticValue(
                tree,
                diagnosticId,
                cancellationToken,
                out severity
            );
            severity = Unescalated(severity);
            return found;
        }

        /// <inheritdoc/>
        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity
        )
        {
            var found = inner.TryGetGlobalDiagnosticValue(
                diagnosticId,
                cancellationToken,
                out severity
            );
            severity = Unescalated(severity);
            return found;
        }
    }

    /// <summary>csc と同じ Win32 資源。資源の file が無ければ版の情報と manifest と icon から作る既定の資源</summary>
    private static Stream? Win32Resources(
        CSharpCommandLineArguments parsed,
        CSharpCompilation compilation
    )
    {
        if (parsed.Win32ResourceFile is { } file)
        {
            return File.OpenRead(file);
        }

        using var manifest = parsed.Win32Manifest is { } path ? File.OpenRead(path) : null;
        using var icon = parsed.Win32Icon is { } iconPath ? File.OpenRead(iconPath) : null;
        return compilation.CreateDefaultWin32Resources(
            versionResource: true,
            parsed.NoWin32Manifest,
            manifest,
            icon
        );
    }

    /// <summary>csc と同じ順の pdb に埋め込む text</summary>
    /// <remarks>
    /// `/embed` の file と、埋め込む source の `#line` が指す file を先に並べ、generator が生成した source をすべて後ろに足す。
    /// csc は generator の出力を `/embed` の有無に関わらず埋め込む。compilation の source は編集後の木の text を使う
    /// </remarks>
    private static ImmutableArray<EmbeddedText> EmbeddedTexts(
        CSharpCommandLineArguments parsed,
        CSharpCompilation compilation
    )
    {
        var generated = compilation.SyntaxTrees.Skip(parsed.SourceFiles.Length);
        if (parsed.EmbeddedFiles.IsDefaultOrEmpty)
        {
            return
            [
                .. generated.Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText())),
            ];
        }

        var ordered = parsed
            .EmbeddedFiles.Select(file => file.Path)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var embedded = ordered.ToHashSet(StringComparer.Ordinal);
        var listed = new HashSet<string>(embedded, StringComparer.Ordinal);
        var trees = new Dictionary<string, SyntaxTree>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees.Take(parsed.SourceFiles.Length))
        {
            if (!embedded.Contains(tree.FilePath) || !trees.TryAdd(tree.FilePath, tree))
            {
                continue;
            }

            ordered.AddRange(
                LineTargets(tree, compilation.Options.SourceReferenceResolver).Where(listed.Add)
            );
        }

        return
        [
            .. ordered.Select(path =>
                trees.TryGetValue(path, out var tree)
                    ? EmbeddedText.FromSource(path, tree.GetText())
                    : FromFile(path, parsed.ChecksumAlgorithm)
            ),
            .. generated.Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText())),
        ];
    }

    /// <summary>有効な `#line` が指す file の解決した path。csc と同じく `#line (…) - (…)` の形は含めない</summary>
    private static IEnumerable<string> LineTargets(
        SyntaxTree tree,
        SourceReferenceResolver? resolver
    ) =>
        tree.GetRoot()
            .DescendantTrivia()
            .Where(trivia => trivia.IsKind(SyntaxKind.LineDirectiveTrivia))
            .Select(trivia => (LineDirectiveTriviaSyntax)trivia.GetStructure()!)
            .Where(directive => directive.IsActive && !directive.ContainsDiagnostics)
            .Select(directive => directive.File.Value as string)
            .OfType<string>()
            .Select(path => resolver?.ResolveReference(path, tree.FilePath))
            .OfType<string>();

    /// <summary>compilation の source でない file の、csc と同じ checksum の算法での埋め込む text</summary>
    private static EmbeddedText FromFile(string path, SourceHashAlgorithm checksum)
    {
        using var stream = File.OpenRead(path);
        return EmbeddedText.FromStream(path, stream, checksum);
    }

    /// <summary>csc と同じ path の置き換え。最初に一致した接頭辞だけを置き換える</summary>
    private static string PathMapped(string path, ImmutableArray<KeyValuePair<string, string>> map)
    {
        foreach (var (from, to) in map)
        {
            if (path.StartsWith(from, StringComparison.Ordinal))
            {
                return to + path[from.Length..];
            }
        }

        return path;
    }
}
