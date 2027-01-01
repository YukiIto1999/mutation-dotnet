using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Mutation.Infrastructure.Roslyn;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

internal sealed partial class ProbeSession
{
    /// <summary>記録された csc の引数からの compilation の組み立てと元の build の再現の確認</summary>
    /// <remarks>
    /// csc と同じく引数から決める source の符号化と checksum・参照・診断の設定・analyzer config
    /// 同じく引数から決める XML 文書と source の解決・generator・analyzer と抑止器
    /// analyzer の読み込みと検査に使うのは CLI の候補の振り分けと同じ <see cref="TargetAnalyzers"/> と <see cref="SourceAdmission"/>
    /// 元の compilation が build を失敗させる診断を出さないことの確認
    /// その後に元の出力が記録された出力と一致するかを調査
    /// analyzer を読めない場合に開かない理由は csc と同じ診断を言えないこと
    /// </remarks>
    /// <param name="compile">記録された csc の起動</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>開いた検査と読み込んだ compiler の版と analyzer と出力の再現の結果(開けなければ理由)</returns>
    internal static async Task<(ProbeSession? Session, ProbeResponse Response)> OpenAsync(
        ProbeCompile compile,
        CancellationToken cancellation
    )
    {
        var parsed = compile.Parsed;
        if (
            parsed.Errors.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } invalid
        )
        {
            return (
                null,
                new ProbeResponse(
                    $"csc の引数を解釈できない: {invalid.GetMessage(CultureInfo.InvariantCulture)}"
                )
            );
        }

        var documents = Documents(parsed);
        var config = GeneratorOptions.Read(parsed.AnalyzerConfigPaths);
        var sources = Sources(parsed, compile.Directory, documents, config);
        var loaded = TargetAnalyzers.Load(
            parsed,
            config,
            new GeneratorExecution.GeneratorLoadContext()
        );
        if (loaded.Failure is not null)
        {
            return (null, new ProbeResponse(loaded.Failure));
        }

        var (driver, original, failure) = Generate(Driver(parsed, config, loaded), sources);
        if (failure is not null)
        {
            return (null, new ProbeResponse(failure));
        }

        var admission = new SourceAdmission(original, loaded);
        var verdict = await admission.JudgeWholeAsync(original, cancellation).ConfigureAwait(false);
        if (Refusal(verdict) is { } refusal)
        {
            return (null, new ProbeResponse(refusal));
        }

        var (emitter, mismatch) = ProbeEmitter.Open(parsed, original, cancellation);
        var byPath = documents
            .GroupBy(document => Path.GetFullPath(document.Tree.FilePath), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var version = typeof(CSharpCompilation)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return (
            new ProbeSession(sources, driver, original, byPath, admission, emitter, mismatch),
            new ProbeResponse(null, version, loaded.Analyzers.Length, mismatch)
        );
    }

    /// <summary>csc と同じ符号化と checksum で並列に読んだ source を引数の順に並べた列</summary>
    private static ProbeDocument[] Documents(CSharpCommandLineArguments parsed)
    {
        var embedded = parsed
            .EmbeddedFiles.Select(file => file.Path)
            .ToHashSet(StringComparer.Ordinal);
        return parsed
            .SourceFiles.AsParallel()
            .AsOrdered()
            .Select(file => Read(file.Path, parsed, embedded.Contains(file.Path)))
            .ToArray();
    }

    /// <summary>generator を走らせる前の compilation (参照・診断の設定・XML 文書と source の解決・厳密名は csc と同一)</summary>
    /// <param name="parsed">記録された csc の引数</param>
    /// <param name="baseDirectory">csc を起動した directory</param>
    /// <param name="documents">読み込んだ source</param>
    /// <param name="config">analyzer config から読んだ設定(無ければ不在)</param>
    private static CSharpCompilation Sources(
        CSharpCommandLineArguments parsed,
        string baseDirectory,
        ProbeDocument[] documents,
        GeneratorOptions? config
    )
    {
        var options = parsed
            .CompilationOptions.WithSyntaxTreeOptionsProvider(config?.DiagnosticOptions)
            .WithXmlReferenceResolver(new XmlFileResolver(baseDirectory))
            .WithSourceReferenceResolver(new SourceFileResolver([], baseDirectory, parsed.PathMap))
            .WithStrongNameProvider(new DesktopStrongNameProvider(parsed.KeyFileSearchPaths));
        var references = parsed.MetadataReferences.Select(reference =>
            (MetadataReference)
                MetadataReference.CreateFromFile(
                    Path.GetFullPath(reference.Reference, baseDirectory),
                    reference.Properties
                )
        );
        return CSharpCompilation.Create(
            parsed.CompilationName,
            documents.Select(document => document.Tree),
            references,
            options
        );
    }

    /// <summary>読み込んだ generator を csc と同じ設定で走らせる driver (generator が無ければ不在)</summary>
    private static CSharpGeneratorDriver? Driver(
        CSharpCommandLineArguments parsed,
        GeneratorOptions? config,
        TargetAnalyzers loaded
    ) =>
        loaded.Generators.IsEmpty
            ? null
            : CSharpGeneratorDriver.Create(
                loaded.Generators,
                loaded.Options.AdditionalFiles,
                parsed.ParseOptions,
                config,
                DriverOptions(parsed)
            );

    /// <summary>
    /// 検査器が元の compilation を受け入れない理由
    /// 判定できないか build を失敗させる error を出せば存在
    /// </summary>
    private static string? Refusal(AdmissionVerdict verdict)
    {
        switch (verdict)
        {
            case AdmissionVerdict.Undecided undecided:
                return undecided.Reason;
            case AdmissionVerdict.Rejected { Diagnostic: var rejection }:
                var present = Project(rejection);
                return $"検査器の元の compilation が error を出す: {present.Document}({present.Line},{present.Column}): error {present.Id}: {present.Message}";
            default:
                return null;
        }
    }

    /// <summary>csc と同じ generator の実行の設定</summary>
    /// <remarks>
    /// 生成した source の path の基点は csc と同じく `/generatedfilesout` の directory (無ければ出力の directory)
    /// path は pdb に埋め込む text と文書の表に入るので違えば元の出力の再現は不可能
    /// csc が `/checksumalgorithm` で上書きするのは generator が足した text の checksum の算法
    /// 算法の既定は SHA-256 (generator の既定は SHA-1)
    /// checksum が pdb の文書の表に入るため同じく算法を上書き
    /// 上書きの設定は Roslyn の内部の設定なので読み込んだ Roslyn に設定があるときに限って設定
    /// 設定が無い Roslyn ではその Roslyn の csc も上書きなし
    /// </remarks>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "csc が generator の実行に渡す内部の設定を、同じ Roslyn に同じ値で渡して csc の出力を再現する"
    )]
    private static GeneratorDriverOptions DriverOptions(CSharpCommandLineArguments parsed)
    {
        var options = new GeneratorDriverOptions(
            IncrementalGeneratorOutputKind.Host,
            baseDirectory: string.IsNullOrWhiteSpace(parsed.GeneratedFilesOutputDirectory)
                ? parsed.OutputDirectory
                : parsed.GeneratedFilesOutputDirectory
        );
        if (
            typeof(GeneratorDriverOptions).GetProperty(
                "ChecksumAlgorithm",
                BindingFlags.Instance | BindingFlags.NonPublic
            )
            is not { CanWrite: true } checksum
        )
        {
            return options;
        }

        object boxed = options;
        checksum.SetValue(boxed, parsed.ChecksumAlgorithm);
        return (GeneratorDriverOptions)boxed;
    }

    /// <summary>csc と同じ符号化と checksum での source 一つの読み込み</summary>
    /// <remarks>
    /// csc と同じく pdb に埋め込む source だけを埋め込める text として読み込み
    /// 埋め込めない text は pdb への出力時に例外
    /// </remarks>
    private static ProbeDocument Read(string path, CSharpCommandLineArguments parsed, bool embedded)
    {
        var bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        var text = SourceText.From(
            stream,
            parsed.Encoding,
            parsed.ChecksumAlgorithm,
            throwIfBinaryDetected: true,
            canBeEmbedded: embedded
        );
        return new ProbeDocument(
            CSharpSyntaxTree.ParseText(text, parsed.ParseOptions, path),
            Convert.ToHexStringLower(SHA256.HashData(bytes))
        );
    }
}
