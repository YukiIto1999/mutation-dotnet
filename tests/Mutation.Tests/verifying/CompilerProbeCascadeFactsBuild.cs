extern alias compilerProbe;

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Mutation.Protocol;
using ProbeLoop = compilerProbe::Mutation.CompilerProbe.ProbeLoop;

namespace Mutation.Tests;

public sealed partial class CompilerProbeCascadeFacts
{
    /// <summary>記録された build の一時の置き場。compile ごとに、source と csc の引数と出力を持つ</summary>
    /// <remarks>出力は csc の引数を解釈した compilation から、csc と同じ設定で書く</remarks>
    private sealed class RecordedFixture : IDisposable
    {
        /// <summary>全 compile の source と出力の root</summary>
        private readonly string root = Directory
            .CreateTempSubdirectory("mutation-probe-cascade-")
            .FullName;

        /// <summary>csc を起動する順の compile の名前と、csc の引数</summary>
        private readonly List<(string Name, List<string> Arguments)> compiles = [];

        /// <summary>三つの compile と、足した compile の build と、テスト出力への配備</summary>
        /// <param name="undeployed">Subject を参照し、テスト出力に配備しない compile の名前と source</param>
        public RecordedFixture(params (string Name, string Source)[] undeployed)
        {
            Add("Subject", Subject);
            Add("Consumer", Consumer, "Subject");
            foreach (var (name, source) in undeployed)
            {
                Add(name, source, "Subject");
            }

            Add("Tests", Tests, "Subject", "Consumer");
            Build(undeployed.Select(compile => compile.Name).ToHashSet(StringComparer.Ordinal));
        }

        /// <summary>Consumer の出力を検査器で作り直せないことにする理由</summary>
        public string? DependentObstacle { get; set; }

        /// <summary>対象を参照するのに csc の記録が無い project の file 名。無ければ不在</summary>
        public string? Unrecorded { get; set; }

        /// <summary>対象の compile の名前</summary>
        public string Target { get; init; } = "Subject";

        /// <summary>テストの project が必要とする project の compile の名前</summary>
        public IReadOnlyList<string> Required { get; init; } = ["Subject", "Consumer", "Tests"];

        /// <summary>Subject の source の path</summary>
        public string SubjectSource => Path.Combine(root, "Subject", "Subject.cs");

        /// <summary>テスト出力の directory</summary>
        private string TestOutput => Path.Combine(root, "bin");

        /// <summary>テスト出力に配備した assembly の path</summary>
        public string Deployed(string name) => Path.Combine(TestOutput, name + ".dll");

        /// <summary>同じ文書の、複数の compile の source への追加と build のやり直し</summary>
        public void Share(string source, params string[] owners)
        {
            var path = Path.Combine(root, "Shared.cs");
            File.WriteAllText(path, source);
            foreach (var (_, arguments) in compiles.Where(compile => owners.Contains(compile.Name)))
            {
                arguments.Add(path);
            }

            Build([]);
        }

        /// <summary>compile の手書きの source の置き換えと build のやり直し</summary>
        /// <param name="name">compile の名前</param>
        /// <param name="source">新しい source</param>
        public void Write(string name, string source)
        {
            File.WriteAllText(Path.Combine(root, name, name + ".cs"), source);
            Build([]);
        }

        /// <summary>compile への csc の引数の追加と build のやり直し</summary>
        /// <param name="name">compile の名前</param>
        /// <param name="argument">足す引数</param>
        public void Extend(string name, string argument)
        {
            Arguments(name).Add(argument);
            Build([]);
        }

        /// <summary>compile の Subject への参照の、参照 assembly から実行時の assembly への付け替えと build のやり直し</summary>
        /// <param name="name">compile の名前</param>
        public void LinkImplementation(string name)
        {
            var arguments = Arguments(name);
            arguments[arguments.IndexOf($"/reference:{Reference("Subject")}")] =
                $"/reference:{Output("Subject")}";
            Build([]);
        }

        /// <summary>対象を参照するのに csc の記録が無い assembly の、テスト出力への配備</summary>
        public void DeployUnrecorded(string name)
        {
            Add(
                name,
                $"public static class {name} {{ public static int Price() => Rates.Price(1, 1); }}",
                "Subject"
            );
            Compile(Path.Combine(root, name), compiles[^1].Arguments);
            compiles.RemoveAt(compiles.Count - 1);
            File.Copy(Output(name), Deployed(name));
        }

        /// <summary>検査器を開き、出力を求めて一か所の編集を調べた応答</summary>
        /// <param name="find">置き換える text。最初の出現を置き換える</param>
        /// <param name="replacement">挿入する text</param>
        /// <param name="document">編集する文書の、root からの相対 path。省略時は対象の source</param>
        public async Task<ProbeResponse> ProbeAsync(
            string find,
            string replacement,
            string? document = null
        )
        {
            var path = document is null ? SubjectSource : Path.Combine(root, document);
            var start = (await File.ReadAllTextAsync(path).ConfigureAwait(false)).IndexOf(
                find,
                StringComparison.Ordinal
            );
            var edit = new ProbeEdit(
                path,
                Convert.ToHexStringLower(
                    SHA256.HashData(await File.ReadAllBytesAsync(path).ConfigureAwait(false))
                ),
                start,
                find.Length,
                replacement
            );
            var open = new ProbeRequest(
                Open: new ProbeSetup(
                    [
                        .. compiles.Select(compile => new ProbeCompilation(
                            ProjectFile(compile.Name),
                            compile.Arguments,
                            compile.Name == "Consumer" ? DependentObstacle : null,
                            Required.Contains(compile.Name)
                        )),
                    ],
                    compiles.FindIndex(compile => compile.Name == Target),
                    TestOutput,
                    Unrecorded is { } project
                        ?
                        [
                            new ProbeUnrecorded(
                                Path.Combine(root, project),
                                [ProjectFile("Subject")]
                            ),
                        ]
                        : []
                )
            );
            var check = new ProbeRequest(
                Check: new ProbeCheck(
                    edit,
                    Path.Combine(root, "emitted", Guid.NewGuid().ToString("N"))
                )
            );
            using var input = new StringReader(
                string.Join(
                    '\n',
                    new[] { open, check }.Select(request =>
                        JsonSerializer.Serialize(request, CompilerProbeContract.Json)
                    )
                )
            );
            await using var output = new StringWriter();
            await ProbeLoop.RunAsync(input, output, CancellationToken.None).ConfigureAwait(false);
            var responses = output
                .ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line =>
                    JsonSerializer.Deserialize<ProbeResponse>(line, CompilerProbeContract.Json)!
                )
                .ToArray();
            return (responses[0].Failure ?? responses[0].Fidelity) is { } broken
                ? throw new InvalidOperationException(broken)
                : responses[1];
        }

        /// <summary>source を編集した、全ての compile のやり直し。テスト出力は変えない</summary>
        /// <param name="find">置き換える text</param>
        /// <param name="replacement">挿入する text</param>
        /// <param name="document">編集する文書の、root からの相対 path。省略時は対象の source</param>
        /// <returns>compile の名前と、書いた assembly の内容</returns>
        public IReadOnlyList<(string Name, byte[] Assembly)> Rebuild(
            string find,
            string replacement,
            string? document = null
        )
        {
            var path = document is null ? SubjectSource : Path.Combine(root, document);
            File.WriteAllText(
                path,
                File.ReadAllText(path).Replace(find, replacement, StringComparison.Ordinal)
            );
            foreach (var (name, arguments) in compiles)
            {
                Compile(Path.Combine(root, name), arguments);
            }

            return
            [
                .. compiles.Select(compile =>
                    (compile.Name, File.ReadAllBytes(Output(compile.Name)))
                ),
            ];
        }

        public void Dispose() => Directory.Delete(root, recursive: true);

        /// <summary>source の書き出しと、csc の引数の組み立て</summary>
        private void Add(string name, string source, params string[] references)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            Directory.CreateDirectory(Path.Combine(directory, "obj", "ref"));
            File.WriteAllText(Path.Combine(directory, name + ".cs"), source);
            compiles.Add(
                (
                    name,
                    [
                        "/target:library",
                        "/deterministic+",
                        "/nostdlib+",
                        $"/out:{Output(name)}",
                        $"/refout:{Reference(name)}",
                        .. Platform()
                            .Concat(references.Select(Reference))
                            .Select(path => $"/reference:{path}"),
                        name + ".cs",
                    ]
                )
            );
        }

        /// <summary>全ての compile と、指定しない compile の出力のテスト出力への配備</summary>
        private void Build(HashSet<string> undeployed)
        {
            Directory.CreateDirectory(TestOutput);
            foreach (var (name, arguments) in compiles)
            {
                Compile(Path.Combine(root, name), arguments);
                if (!undeployed.Contains(name))
                {
                    File.Copy(Output(name), Deployed(name), overwrite: true);
                }
            }
        }

        /// <summary>compile の csc の引数</summary>
        private List<string> Arguments(string name) =>
            compiles.Single(compile => compile.Name == name).Arguments;

        /// <summary>compile の project の path</summary>
        private string ProjectFile(string name) => Path.Combine(root, name, name + ".csproj");

        /// <summary>csc が書く assembly の path</summary>
        public string Output(string name) => Path.Combine(root, name, "obj", name + ".dll");

        /// <summary>csc が書く参照 assembly の path</summary>
        private string Reference(string name) =>
            Path.Combine(root, name, "obj", "ref", name + ".dll");

        /// <summary>この process が読み込める、object を持つ assembly</summary>
        private static IEnumerable<string> Platform() =>
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(path =>
                    Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll"
                );

        /// <summary>csc の引数一つ分の compile と出力</summary>
        private static void Compile(string directory, IReadOnlyList<string> arguments)
        {
            var parsed = CSharpCommandLineParser.Default.Parse(
                arguments,
                directory,
                sdkDirectory: null
            );
            var trees = parsed.SourceFiles.Select(file =>
                CSharpSyntaxTree.ParseText(
                    SourceText.From(
                        File.ReadAllText(file.Path),
                        parsed.Encoding,
                        parsed.ChecksumAlgorithm
                    ),
                    parsed.ParseOptions,
                    file.Path
                )
            );
            var references = parsed.MetadataReferences.Select(reference =>
                MetadataReference.CreateFromFile(reference.Reference, reference.Properties)
            );
            var compilation = CSharpCompilation.Create(
                parsed.CompilationName,
                trees,
                references,
                parsed.CompilationOptions
            );
            using var assembly = File.Create(
                Path.Combine(parsed.OutputDirectory, parsed.OutputFileName!)
            );
            using var reference = File.Create(parsed.OutputRefFilePath!);
            using var win32 = compilation.CreateDefaultWin32Resources(
                versionResource: true,
                parsed.NoWin32Manifest,
                manifestContents: null,
                iconInIcoFormat: null
            );
            var result = compilation.Emit(
                assembly,
                win32Resources: win32,
                manifestResources: parsed.ManifestResources,
                options: parsed
                    .EmitOptions.WithOutputNameOverride(parsed.OutputFileName!)
                    .WithIncludePrivateMembers(false),
                metadataPEStream: reference
            );
            if (!result.Success)
            {
                throw new InvalidOperationException(
                    string.Join(
                        Environment.NewLine,
                        result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                    )
                );
            }
        }
    }
}
