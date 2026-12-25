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
    private ProbeImages original = new([], []);

    /// <summary>出力の設定の組み立て</summary>
    /// <remarks>参照 assembly を常に書くので、csc が `/refout` を受けたときと同じく private member を参照 assembly に含めない</remarks>
    /// <param name="parsed">記録された csc の引数</param>
    private ProbeEmitter(CSharpCommandLineArguments parsed)
    {
        this.parsed = parsed;
        var pdb = parsed.PdbPath ?? Path.ChangeExtension(Output, ".pdb");
        options = parsed.EmitOptions.WithOutputNameOverride(parsed.OutputFileName!).WithPdbFilePath(PathMapped(pdb, parsed.PathMap))
            .WithIncludePrivateMembers(false);
    }

    /// <summary>元の build が書いた assembly の絶対 path</summary>
    private string Output => Path.Combine(parsed.OutputDirectory, parsed.OutputFileName!);

    /// <summary>元の compilation の出力と記録された出力の照合</summary>
    /// <param name="parsed">記録された csc の引数</param>
    /// <param name="original">元の compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>出力の手順と、一致しない理由。一致すれば理由は不在で、一致しなければ手順は不在</returns>
    internal static (ProbeEmitter? Emitter, string? Mismatch) Open(CSharpCommandLineArguments parsed, CSharpCompilation original, CancellationToken cancellation)
    {
        if (parsed.OutputFileName is null || parsed.EmitOptions.EmitMetadataOnly)
        {
            return (null, "csc の引数が出力の file 名を持たないか、参照 assembly だけを書く");
        }

        var emitter = new ProbeEmitter(parsed);
        using var pe = new MemoryStream();
        using var pdb = parsed.EmitPdbFile ? new MemoryStream() : null;
        using var reference = new MemoryStream();
        var (emitted, failure) = emitter.Emit(original, pe, pdb, reference, cancellation);
        if (!emitted)
        {
            return (null, $"元の compilation を出力できない: {failure}");
        }

        if (!File.Exists(emitter.Output) || !File.ReadAllBytes(emitter.Output).AsSpan().SequenceEqual(pe.ToArray()))
        {
            return (null, $"元の compilation の出力が記録された出力 '{emitter.Output}' と一致しない");
        }

        if (parsed.OutputRefFilePath is { } recorded && (!File.Exists(recorded) || !File.ReadAllBytes(recorded).AsSpan().SequenceEqual(reference.ToArray())))
        {
            return (null, $"元の compilation の参照 assembly が記録された出力 '{recorded}' と一致しない");
        }

        emitter.original = Images(pe, reference);
        return (emitter, null);
    }

    /// <summary>入力を変えた compilation の出力の書き出し</summary>
    /// <param name="compilation">編集を当てたか、参照を差し替えた compilation</param>
    /// <param name="directory">出力を書く directory</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>書いた出力か、書けない理由</returns>
    internal (ProbeWritten? Written, string? Failure) Write(CSharpCompilation compilation, string directory, CancellationToken cancellation)
    {
        Directory.CreateDirectory(directory);
        var assembly = Path.Combine(directory, parsed.OutputFileName!);
        var symbols = parsed.EmitPdbFile ? Path.Combine(directory, Path.GetFileName(parsed.PdbPath ?? Path.ChangeExtension(Output, ".pdb"))) : null;
        using var pe = new MemoryStream();
        using var reference = new MemoryStream();
        using (var pdb = symbols is null ? null : File.Create(symbols))
        {
            var (emitted, failure) = Emit(compilation, pe, pdb, reference, cancellation);
            if (!emitted)
            {
                return (null, failure);
            }
        }

        var images = Images(pe, reference);
        using (var file = File.Create(assembly))
        {
            file.Write(images.Assembly.AsSpan());
        }

        return (new ProbeWritten(assembly, symbols, images,
            AssemblyChanged: !images.Assembly.AsSpan().SequenceEqual(original.Assembly.AsSpan()),
            ReferenceChanged: !images.Reference.AsSpan().SequenceEqual(original.Reference.AsSpan())), null);
    }

    /// <summary>書き終えた stream の byte 列</summary>
    private static ProbeImages Images(MemoryStream pe, MemoryStream reference) =>
        new(ImmutableCollectionsMarshal.AsImmutableArray(pe.ToArray()), ImmutableCollectionsMarshal.AsImmutableArray(reference.ToArray()));

    /// <summary>csc と同じ資源と設定での出力</summary>
    /// <remarks>
    /// build を失敗させる診断は、抑止器を含めて検査が判定済みである。csc は抑止器が抑止した警告を Error に上げずに出力するが、
    /// <see cref="Compilation.Emit(Stream, Stream?, Stream?, Stream?, IEnumerable{ResourceDescription}?, EmitOptions?, IMethodSymbol?, Stream?, IEnumerable{EmbeddedText}?, Stream?, CancellationToken)"/>
    /// は抑止器を走らせないので、警告を Error に上げない設定で出力する。診断の重さは出力の byte 列に入らない
    /// </remarks>
    private (bool Emitted, string? Failure) Emit(CSharpCompilation compilation, Stream pe, Stream? pdb, Stream reference, CancellationToken cancellation)
    {
        using var win32 = Win32Resources(compilation);
        using var sourceLink = parsed.SourceLink is { } link ? File.OpenRead(link) : null;
        var result = Unescalated(compilation).Emit(pe, pdb, xmlDocumentationStream: null, win32, parsed.ManifestResources, options, debugEntryPoint: null,
            sourceLink, EmbeddedTexts(compilation), reference, cancellation);
        return result.Success
            ? (true, null)
            : (false, string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(3)
                .Select(d => $"{d.Id}: {d.GetMessage(CultureInfo.InvariantCulture)}")));
    }

    /// <summary>警告を Error に上げる設定を、全体の設定と診断ごとの設定と文書ごとの設定から外した compilation</summary>
    private static CSharpCompilation Unescalated(CSharpCompilation compilation)
    {
        var options = compilation.Options;
        return compilation.WithOptions(options
            .WithGeneralDiagnosticOption(options.GeneralDiagnosticOption == ReportDiagnostic.Error ? ReportDiagnostic.Default : options.GeneralDiagnosticOption)
            .WithSpecificDiagnosticOptions(options.SpecificDiagnosticOptions.Select(pair => KeyValuePair.Create(pair.Key, Unescalated(pair.Value))))
            .WithSyntaxTreeOptionsProvider(options.SyntaxTreeOptionsProvider is { } provider ? new UnescalatedTreeOptions(provider) : null));
    }

    /// <summary>Error を Warning に下げた診断の重さ</summary>
    private static ReportDiagnostic Unescalated(ReportDiagnostic report) => report == ReportDiagnostic.Error ? ReportDiagnostic.Warn : report;

    /// <summary>文書ごとの診断の設定から Error を Warning に下げた設定。生成された code かの判定はそのまま使う</summary>
    /// <param name="inner">元の文書ごとの設定</param>
    private sealed class UnescalatedTreeOptions(SyntaxTreeOptionsProvider inner) : SyntaxTreeOptionsProvider
    {
        /// <inheritdoc/>
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => inner.IsGenerated(tree, cancellationToken);

        /// <inheritdoc/>
        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            var found = inner.TryGetDiagnosticValue(tree, diagnosticId, cancellationToken, out severity);
            severity = Unescalated(severity);
            return found;
        }

        /// <inheritdoc/>
        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            var found = inner.TryGetGlobalDiagnosticValue(diagnosticId, cancellationToken, out severity);
            severity = Unescalated(severity);
            return found;
        }
    }

    /// <summary>csc と同じ Win32 資源。資源の file が無ければ版の情報と manifest と icon から作る既定の資源</summary>
    private Stream? Win32Resources(CSharpCompilation compilation)
    {
        if (parsed.Win32ResourceFile is { } file)
        {
            return File.OpenRead(file);
        }

        using var manifest = parsed.Win32Manifest is { } path ? File.OpenRead(path) : null;
        using var icon = parsed.Win32Icon is { } iconPath ? File.OpenRead(iconPath) : null;
        return compilation.CreateDefaultWin32Resources(versionResource: true, parsed.NoWin32Manifest, manifest, icon);
    }

    /// <summary>csc と同じ順の pdb に埋め込む text</summary>
    /// <remarks>
    /// `/embed` の file と、埋め込む source の `#line` が指す file を先に並べ、generator が生成した source をすべて後ろに足す。
    /// csc は generator の出力を `/embed` の有無に関わらず埋め込む。compilation の source は編集後の木の text を使う
    /// </remarks>
    private ImmutableArray<EmbeddedText> EmbeddedTexts(CSharpCompilation compilation)
    {
        var generated = compilation.SyntaxTrees.Skip(parsed.SourceFiles.Length);
        if (parsed.EmbeddedFiles.IsDefaultOrEmpty)
        {
            return [.. generated.Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText()))];
        }

        var ordered = parsed.EmbeddedFiles.Select(file => file.Path).Distinct(StringComparer.Ordinal).ToList();
        var embedded = ordered.ToHashSet(StringComparer.Ordinal);
        var listed = new HashSet<string>(embedded, StringComparer.Ordinal);
        var trees = new Dictionary<string, SyntaxTree>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees.Take(parsed.SourceFiles.Length))
        {
            if (!embedded.Contains(tree.FilePath) || !trees.TryAdd(tree.FilePath, tree))
            {
                continue;
            }

            ordered.AddRange(LineTargets(tree, compilation.Options.SourceReferenceResolver).Where(listed.Add));
        }

        return [.. ordered.Select(path => trees.TryGetValue(path, out var tree) ? EmbeddedText.FromSource(path, tree.GetText()) : FromFile(path)),
            .. generated.Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText()))];
    }

    /// <summary>有効な `#line` が指す file の解決した path。csc と同じく `#line (…) - (…)` の形は含めない</summary>
    private static IEnumerable<string> LineTargets(SyntaxTree tree, SourceReferenceResolver? resolver) =>
        tree.GetRoot().DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.LineDirectiveTrivia))
            .Select(trivia => (LineDirectiveTriviaSyntax)trivia.GetStructure()!)
            .Where(directive => directive.IsActive && !directive.ContainsDiagnostics)
            .Select(directive => directive.File.Value as string)
            .OfType<string>()
            .Select(path => resolver?.ResolveReference(path, tree.FilePath))
            .OfType<string>();

    /// <summary>compilation の source でない file の、csc と同じ checksum の算法での埋め込む text</summary>
    private EmbeddedText FromFile(string path)
    {
        using var stream = File.OpenRead(path);
        return EmbeddedText.FromStream(path, stream, parsed.ChecksumAlgorithm);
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

/// <summary>一つの compilation の出力の byte 列</summary>
/// <param name="Assembly">実行時の assembly</param>
/// <param name="Reference">参照 assembly</param>
internal sealed record ProbeImages(ImmutableArray<byte> Assembly, ImmutableArray<byte> Reference);

/// <summary>入力を変えた compilation から書いた出力と、元の出力との違い</summary>
/// <param name="Assembly">書いた assembly の絶対 path</param>
/// <param name="Symbols">書いた pdb の絶対 path。元の build が pdb を別の file に書かなければ不在</param>
/// <param name="Images">書いた byte 列</param>
/// <param name="AssemblyChanged">実行時の assembly が元と byte 単位で違うか</param>
/// <param name="ReferenceChanged">参照 assembly が元と byte 単位で違うか。同じなら、この assembly を参照する csc の出力は変わらない</param>
internal sealed record ProbeWritten(string Assembly, string? Symbols, ProbeImages Images, bool AssemblyChanged, bool ReferenceChanged);
