using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Mutation.Infrastructure.Roslyn;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

internal sealed partial class ProbeSession
{
    /// <summary>記録された csc の引数からの compilation の組み立て</summary>
    /// <remarks>
    /// csc と同じく、source の符号化と checksum、参照、診断の設定、analyzer config、XML 文書と source の解決、generator を引数から決める。
    /// 抑止器は走らせず、外し得る診断の ID だけを返す。analyzer を読めなければ、抑止器を知り尽くせないので開かない
    /// </remarks>
    /// <param name="directory">csc を起動した作業 directory</param>
    /// <param name="arguments">記録された csc の引数</param>
    /// <returns>開いた検査と、読み込んだ compiler の版と外し得る ID。開けなければ理由</returns>
    internal static (ProbeSession? Session, ProbeResponse Response) Open(string directory, IReadOnlyList<string> arguments)
    {
        var parsed = CSharpCommandLineParser.Default.Parse(arguments, directory, sdkDirectory: null);
        if (parsed.Errors.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } invalid)
        {
            return (null, new ProbeResponse($"csc の引数を解釈できない: {invalid.GetMessage(CultureInfo.InvariantCulture)}"));
        }

        var baseDirectory = parsed.BaseDirectory ?? directory;
        var documents = parsed.SourceFiles.AsParallel().AsOrdered().Select(file => Read(file.Path, parsed)).ToArray();
        var config = GeneratorOptions.Read(parsed.AnalyzerConfigPaths);
        var options = parsed.CompilationOptions
            .WithSyntaxTreeOptionsProvider(config?.DiagnosticOptions)
            .WithXmlReferenceResolver(new XmlFileResolver(baseDirectory))
            .WithSourceReferenceResolver(new SourceFileResolver([], baseDirectory, parsed.PathMap))
            .WithStrongNameProvider(new DesktopStrongNameProvider(parsed.KeyFileSearchPaths));
        var references = parsed.MetadataReferences
            .Select(reference => (MetadataReference)MetadataReference.CreateFromFile(Path.GetFullPath(reference.Reference, baseDirectory), reference.Properties));
        var sources = CSharpCompilation.Create(parsed.CompilationName, documents.Select(document => document.Tree), references, options);
        var (generators, suppressible, loadFailure) = Load(parsed);
        if (loadFailure is not null)
        {
            return (null, new ProbeResponse(loadFailure));
        }

        var additional = parsed.AdditionalFiles.Select(file => (AdditionalText)new GeneratorExecution.FileAdditionalText(file.Path)).ToImmutableArray();
        var created = generators.IsEmpty ? null : CSharpGeneratorDriver.Create(generators, additional, parsed.ParseOptions, config);
        var (driver, original, failure) = Generate(created, sources);
        if (failure is not null)
        {
            return (null, new ProbeResponse(failure));
        }

        var mentioned = original.SyntaxTrees.SelectMany(tree => CompilerIds(tree.GetText())).ToHashSet(StringComparer.Ordinal);
        var byPath = documents.GroupBy(document => Path.GetFullPath(document.Tree.FilePath), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var version = typeof(CSharpCompilation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return (new ProbeSession(sources, driver, original, byPath, mentioned), new ProbeResponse(null, version, [.. suppressible]));
    }

    /// <summary>csc と同じ符号化と checksum での source 一つの読み込み</summary>
    private static ProbeDocument Read(string path, CSharpCommandLineArguments parsed)
    {
        var bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        var text = SourceText.From(stream, parsed.Encoding, parsed.ChecksumAlgorithm, throwIfBinaryDetected: true);
        return new ProbeDocument(CSharpSyntaxTree.ParseText(text, parsed.ParseOptions, path), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    /// <summary>analyzer 参照の generator と、抑止器が外し得る診断の ID</summary>
    /// <remarks>analyzer の実行を省く引数では、抑止器も走らないので外し得る ID は無い</remarks>
    /// <returns>generator、外し得る ID、読めなければ理由</returns>
    private static (ImmutableArray<ISourceGenerator> Generators, IReadOnlySet<string> Suppressible, string? Failure) Load(CSharpCommandLineArguments parsed)
    {
        var loader = new GeneratorExecution.PathAnalyzerAssemblyLoader(new GeneratorExecution.GeneratorLoadContext());
        var generators = ImmutableArray.CreateBuilder<ISourceGenerator>();
        var suppressible = new SortedSet<string>(StringComparer.Ordinal);
        string? failure = null;
        void Observe(object? sender, AnalyzerLoadFailureEventArgs loadFailure)
        {
            if (loadFailure.ErrorCode != AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers)
            {
                failure ??= $"analyzer を読めない: {loadFailure.Message}";
            }
        }

        foreach (var reference in parsed.ResolveAnalyzerReferences(loader))
        {
            if (reference is not AnalyzerFileReference file)
            {
                return ([], suppressible, $"analyzer を読めない: {reference.Display}");
            }

            file.AnalyzerLoadFailed += Observe;
            generators.AddRange(file.GetGenerators(LanguageNames.CSharp));
            if (!parsed.SkipAnalyzers)
            {
                suppressible.UnionWith(file.GetAnalyzers(LanguageNames.CSharp).OfType<DiagnosticSuppressor>()
                    .SelectMany(suppressor => suppressor.SupportedSuppressions).Select(descriptor => descriptor.SuppressedDiagnosticId));
            }

            file.AnalyzerLoadFailed -= Observe;
        }

        return (generators.ToImmutable(), suppressible, failure);
    }
}
