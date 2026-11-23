using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;

namespace Mutation.Tests;

public sealed partial class CompilerCapturesFacts
{
    /// <summary>SDK の root と compiler と project の file を置いた一時の build の状態</summary>
    private sealed class CapturedProject : IDisposable
    {
        /// <summary>この状態の一時 directory</summary>
        private readonly string root = Directory.CreateTempSubdirectory("mutation-capture-facts").FullName;

        /// <summary>名前から実 file の絶対 path への対応</summary>
        private readonly Dictionary<string, string> files;

        /// <summary>SDK の外の analyzer の絶対 path</summary>
        private string? analyzer;

        /// <summary>build event を持つ評価か</summary>
        private bool buildEvents;

        /// <summary>入力と成果物を初期の内容で置いた状態の作成</summary>
        public CapturedProject()
        {
            files = new Dictionary<string, string>
            {
                ["project"] = Path.Combine(root, "src", "Target.csproj"),
                ["import"] = Path.Combine(root, "src", "Directory.Build.props"),
                ["sdk-import"] = Path.Combine(root, "dotnet", "sdk", "Sdk.targets"),
                ["source"] = Path.Combine(root, "src", "Target.cs"),
                ["additional-file"] = Path.Combine(root, "src", "data.txt"),
                ["analyzer-config"] = Path.Combine(root, "src", ".editorconfig"),
                ["reference"] = Path.Combine(root, "dotnet", "packs", "System.Runtime.dll"),
                ["assets"] = Path.Combine(root, "src", "obj", "project.assets.json"),
                ["compiler"] = Path.Combine(root, "dotnet", "sdk", "Roslyn", "csc.dll"),
                ["compiler-host"] = Path.Combine(root, "dotnet", "sdk", "Roslyn", "csc"),
                ["output"] = Path.Combine(root, "src", "obj", "Target.dll"),
                ["reference-output"] = Path.Combine(root, "src", "obj", "ref", "Target.dll"),
                ["runtime-output"] = Path.Combine(root, "src", "bin", "Target.dll"),
            };
            foreach (var (name, path) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, name is "project" or "import" or "sdk-import" ? "<Project><!--a--></Project>" : $"initial {name}");
            }
        }

        /// <summary>記録と照合に渡す評価</summary>
        public CompileEvaluation Evaluation =>
            new(
                files["project"],
                "Debug",
                "AnyCPU",
                "net10.0",
                "evaluation",
                [files["project"], files["import"], files["sdk-import"]],
                files["assets"],
                files["runtime-output"],
                Path.Combine(root, "dotnet") + Path.DirectorySeparatorChar,
                buildEvents,
                null,
                files["assets"]
            );

        /// <summary>記録する実際の csc 呼出し</summary>
        public CscInvocation Invocation =>
            new(
                files["project"],
                [
                    "/target:library",
                    "/nostdlib+",
                    $"/out:{files["output"]}",
                    $"/refout:{files["reference-output"]}",
                    $"/reference:{files["reference"]}",
                    .. analyzer is null ? Array.Empty<string>() : new[] { $"/analyzer:{analyzer}" },
                    $"/additionalfile:{files["additional-file"]}",
                    $"/analyzerconfig:{files["analyzer-config"]}",
                    files["source"],
                ],
                files["output"]
            );

        /// <summary>記録の置き場</summary>
        private string Store => CompilerCaptures.StoreIn(Path.Combine(root, "work"));

        /// <summary>名前の file の絶対 path</summary>
        public string PathOf(string name) => files[name];

        /// <summary>現在の状態の compile の記録</summary>
        public void Save() =>
            CompilerCaptures.Save(Store, Evaluation, CompilerCaptures.Identify(files["compiler-host"])!, Invocation);

        /// <summary>現在の状態と記録の照合</summary>
        /// <param name="evaluation">照合する評価 不在なら記録時と同じ評価</param>
        public CscInvocation? Recover(CompileEvaluation? evaluation = null) =>
            CompilerCaptures.Recover(Store, evaluation ?? Evaluation, CompilerCaptures.Identify);

        /// <summary>置き場にある記録の file 一件</summary>
        public string RecordFile() => Directory.EnumerateFiles(Store).Single();

        /// <summary>置き場にある記録の数</summary>
        public int RecordCount() => Directory.Exists(Store) ? Directory.EnumerateFiles(Store).Count() : 0;

        /// <summary>大きさを保った別の内容への置換と 更新時刻の過去への巻き戻し</summary>
        /// <param name="name">置換する file の名前</param>
        public void ReplaceKeepingSizeWithOlderTime(string name)
        {
            var path = files[name];
            var content = File.ReadAllText(path);
            var replaced = content.Contains("<!--a-->", StringComparison.Ordinal)
                ? content.Replace("<!--a-->", "<!--b-->", StringComparison.Ordinal)
                : "x" + content[1..];
            if (replaced.Length != content.Length || replaced == content)
            {
                throw new InvalidOperationException($"大きさを保った置換ができない: {name}");
            }

            File.WriteAllText(path, replaced);
            File.SetLastWriteTimeUtc(path, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        /// <summary>範囲を閉じない理由の付与</summary>
        /// <param name="reason">範囲を閉じない理由</param>
        public void Open(string reason)
        {
            if (reason == "build-event")
            {
                buildEvents = true;
                return;
            }

            if (reason == "external-analyzer")
            {
                analyzer = Emit("Plain", "public sealed class Plain { }");
                return;
            }

            if (reason == "generator")
            {
                analyzer = Emit(
                    "Marker",
                    """
                    using Microsoft.CodeAnalysis;

                    [Generator]
                    public sealed class MarkerGenerator : IIncrementalGenerator
                    {
                        public void Initialize(IncrementalGeneratorInitializationContext context) { }
                    }
                    """
                );
                return;
            }

            var element = reason switch
            {
                "using-task" => """<UsingTask TaskName="Custom" AssemblyFile="custom.dll" />""",
                "exec" => """<Target Name="Run"><Exec Command="true" /></Target>""",
                "read-lines" => """<Target Name="Read"><ReadLinesFromFile File="extra.txt" /></Target>""",
                "target-glob" => """<Target Name="Read"><ItemGroup><Compile Include="extra/*.cs" /></ItemGroup></Target>""",
                "target-property" => """<Target Name="Set"><PropertyGroup><DefineConstants>OTHER</DefineConstants></PropertyGroup></Target>""",
                "target-file-selection" => """<Target Name="Select"><ItemGroup><Compile Include="extra.cs" Condition="Exists('flag')" /></ItemGroup></Target>""",
                _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "未知の理由"),
            };
            File.WriteAllText(files["import"], $"<Project>{element}</Project>");
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(root, recursive: true);

        /// <summary>SDK の外に置く analyzer の assembly の生成</summary>
        private string Emit(string name, string source)
        {
            var references = Snippet
                .References.Append(MetadataReference.CreateFromFile(typeof(ISourceGenerator).Assembly.Location))
                .OfType<PortableExecutableReference>()
                .DistinctBy(reference => reference.FilePath, StringComparer.Ordinal);
            var compilation = CSharpCompilation.Create(
                name,
                [CSharpSyntaxTree.ParseText(source)],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            var path = Path.Combine(root, "analyzers", $"{name}.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var emitted = compilation.Emit(path);
            if (!emitted.Success)
            {
                throw new InvalidOperationException(
                    string.Join("\n", emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
                );
            }

            return path;
        }
    }
}
