using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Mutation.CompilerProbe;

/// <summary>
/// csc と同じ引数での compilation の出力
/// 元の出力の再現の確認と編集を当てた compilation の出力
/// </summary>
/// <remarks>
/// csc の出力の手順に倣って引数から決める出力名と pdb の path・既定の Win32 資源・manifest 資源・source link・埋め込む text
/// 編集を当てた compilation の出力の書き出しは元の compilation の出力が記録された出力の file と byte 単位で一致した場合に限定
/// </remarks>
internal sealed class ProbeEmitter
{
    /// <summary>記録された csc の引数</summary>
    private readonly CSharpCommandLineArguments parsed;

    /// <summary>csc と同じ出力名と pdb の path を持つ出力の設定</summary>
    private readonly EmitOptions options;

    /// <summary>元の compilation の出力</summary>
    private readonly ProbeImages original;

    /// <summary>元の compilation から method の本体を除いた形</summary>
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
    /// <returns>
    /// 出力の手順と不一致の理由
    /// 一致すれば理由は不在で一致しなければ手順は不在
    /// </returns>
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

        // 参照 assembly を常に書くので csc が `/refout` を受けたときと同じく private member を参照 assembly に含めない設定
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
    /// <param name="compilation">編集を当てたか参照を差し替えた compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>出力か出力できない理由</returns>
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

    /// <summary>method の本体を除き private な宣言を残した assembly の byte 列(出力できなければ不在)</summary>
    private static byte[]? Surface(CSharpCompilation compilation, CancellationToken cancellation)
    {
        using var image = new MemoryStream();
        return EmitDiagnosticOptions
            .Unescalated(compilation)
            .Emit(
                image,
                options: new EmitOptions(metadataOnly: true),
                cancellationToken: cancellation
            )
            .Success
            ? image.ToArray()
            : null;
    }

    /// <summary>出力した byte 列と記録された出力の file が一致するかの判定</summary>
    private static bool Recorded(string path, ImmutableArray<byte> content) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content.AsSpan());

    /// <summary>csc と同じ資源と設定での出力</summary>
    /// <remarks>
    /// build を失敗させる診断は抑止器を含めて検査が判定済み
    /// csc では抑止器が抑止した警告を Error に上げずに出力
    /// 一方で<see cref="Compilation.Emit(Stream, Stream?, Stream?, Stream?, IEnumerable{ResourceDescription}?, EmitOptions?, IMethodSymbol?, Stream?, IEnumerable{EmbeddedText}?, Stream?, CancellationToken)"/>は抑止器を走らせないので警告を Error に上げない設定で出力
    /// 出力の byte 列に診断の重さの情報なし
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
        using var win32 = CscEmitInputs.Win32Resources(parsed, compilation);
        using var sourceLink = parsed.SourceLink is { } link ? File.OpenRead(link) : null;
        var result = EmitDiagnosticOptions
            .Unescalated(compilation)
            .Emit(
                assembly,
                symbols,
                xmlDocumentationStream: null,
                win32,
                parsed.ManifestResources,
                options,
                debugEntryPoint: null,
                sourceLink,
                CscEmitInputs.EmbeddedTexts(parsed, compilation),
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

    /// <summary>
    /// csc と同じ path の置き換え
    /// 置き換えるのは最初に一致した接頭辞だけ
    /// </summary>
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
