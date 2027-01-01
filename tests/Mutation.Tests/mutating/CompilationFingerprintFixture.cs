using Mutation.Domain;
using Mutation.Infrastructure;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class CompilationFingerprintFacts
{
    /// <summary>csc の引数が指す実 file とテスト assembly の directory と worker の実体を持つ検査環境</summary>
    private sealed class ClosureProject : IDisposable
    {
        /// <summary>この環境の一時 directory</summary>
        private readonly string root = Directory
            .CreateTempSubdirectory("mutation-closure-facts")
            .FullName;

        /// <summary>入力の名前から実 file の絶対 path への対応</summary>
        private readonly Dictionary<string, string> inputs;

        /// <summary>engine 自身が成果物を書く directory の絶対 path</summary>
        private readonly string ownedDirectory;

        /// <summary>実行時のテスト assembly を置く directory</summary>
        public string TestOutputDirectory => Path.GetDirectoryName(inputs["test-assembly"])!;

        /// <summary>全入力の file を初期の内容で置いた環境の作成</summary>
        /// <param name="outputInsideTests">engine 自身の directory をテスト assembly の directory の中に置くか</param>
        public ClosureProject(bool outputInsideTests = false)
        {
            inputs = new Dictionary<string, string>
            {
                ["source"] = Path.Combine(root, "src", "Target.cs"),
                ["other-source"] = Path.Combine(root, "src", "Other.cs"),
                ["reference"] = Path.Combine(root, "refs", "Lib.dll"),
                ["analyzer"] = Path.Combine(root, "analyzers", "Generator.dll"),
                ["additional-file"] = Path.Combine(root, "src", "data.txt"),
                ["analyzer-config"] = Path.Combine(root, ".editorconfig"),
                // 引数の区切りの「,」を名前に含む file は MSBuild が引用符で囲んで渡す対象
                ["resource"] = Path.Combine(root, "src", "strings,en.bin"),
                ["embedded"] = Path.Combine(root, "src", "embedded.txt"),
                ["test-assembly"] = Path.Combine(root, "tests", "bin", "Tests.dll"),
                ["test-support-file"] = Path.Combine(root, "tests", "bin", "config.json"),
                ["test-nested-support-file"] = Path.Combine(
                    root,
                    "tests",
                    "bin",
                    "data",
                    "sample.txt"
                ),
                ["test-results-data"] = Path.Combine(
                    root,
                    "tests",
                    "bin",
                    "TestResults",
                    "data.json"
                ),
                ["worker-host"] = Path.Combine(root, "host", "dotnet"),
                ["worker-assembly"] = Path.Combine(root, "worker", "Mutation.Worker.dll"),
                ["worker-runtimeconfig"] = Path.Combine(
                    root,
                    "worker",
                    "Mutation.Worker.runtimeconfig.json"
                ),
                ["worker-deps"] = Path.Combine(root, "worker", "Mutation.Worker.deps.json"),
                ["worker-dependency"] = Path.Combine(root, "worker", "Dependency.dll"),
                ["project"] = Path.Combine(root, "src", "Target.csproj"),
                ["test-project"] = Path.Combine(root, "tests", "Tests.csproj"),
                ["test-source"] = Path.Combine(root, "tests", "Checks.cs"),
                ["upstream-project"] = Path.Combine(root, "lib", "Lib.csproj"),
                ["upstream-source"] = Path.Combine(root, "lib", "Lib.cs"),
                ["upstream-config"] = Path.Combine(root, "lib", ".globalconfig"),
            };
            ownedDirectory = outputInsideTests
                ? Path.Combine(root, "tests", "bin", "engine-output")
                : Path.Combine(root, "out");
            foreach (var (name, path) in inputs)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"initial {name}");
            }
        }

        /// <summary>
        /// 再利用の同一性の計算
        /// 走行共通の部分の捕捉からのやり直し
        /// </summary>
        public Result<ReuseIdentity, UnverifiedInput> Compute(
            ReuseSettings? settings = null,
            string? extraArgument = null,
            ChangedLines? changes = null,
            string selection = "",
            string? outputDirectory = null,
            TargetGraph? graph = null,
            WorkerHost? worker = null
        ) =>
            CompilationFingerprint
                .Capture(
                    settings ?? Baseline,
                    outputDirectory ?? ownedDirectory,
                    worker ?? Worker()
                )
                .IsFailed(out var unverified, out var run)
                ? unverified
                : CompilationFingerprint.Compute(
                    run,
                    Invocation(extraArgument),
                    graph ?? Graph(),
                    inputs["test-assembly"],
                    changes,
                    selection,
                    InputClosure.HashOf
                );

        /// <summary>この環境の worker の実体</summary>
        /// <param name="relativeHost">host 実行体を現在の directory からの相対 path で示すか</param>
        /// <param name="relativeAssembly">worker assembly を現在の directory からの相対 path で示すか</param>
        /// <returns>指定の形で同じ file を指す worker</returns>
        public WorkerHost Worker(bool relativeHost = false, bool relativeAssembly = false) =>
            new(
                Shown(inputs["worker-host"], relativeHost),
                Shown(inputs["worker-assembly"], relativeAssembly)
            );

        /// <summary>入力の名前の実 file の絶対 path</summary>
        /// <param name="input">入力の名前</param>
        /// <returns>絶対 path</returns>
        public string PathOf(string input) => inputs[input];

        /// <summary>対象とテストと上流の project 一つの入力を持つ graph</summary>
        /// <param name="unbuilt">compile の記録の無い参照先を持たせるか</param>
        /// <returns>この環境の file を指す graph</returns>
        public TargetGraph Graph(bool unbuilt = false) =>
            new(
                new ProjectInputs(
                    inputs["project"],
                    [inputs["source"], inputs["other-source"]],
                    [inputs["reference"]]
                ),
                new ProjectInputs(inputs["test-project"], [inputs["test-source"]], []),
                [
                    new ProjectInputs(
                        inputs["upstream-project"],
                        [inputs["upstream-source"]],
                        [inputs["upstream-config"]]
                    ),
                ],
                unbuilt ? [Path.Combine(root, "native", "Native.vcxproj")] : []
            );

        /// <summary>
        /// 入力の file の内容の変更
        /// worker-added-file は worker assembly の directory への file の追加
        /// </summary>
        public void Change(string input)
        {
            if (input == "worker-added-file")
            {
                File.WriteAllText(
                    Path.Combine(Path.GetDirectoryName(inputs["worker-assembly"])!, "Added.dll"),
                    "added"
                );
                return;
            }

            File.AppendAllText(inputs[input], " changed");
        }

        /// <summary>入力の file の消去か test-directory と worker-directory の消去</summary>
        public void Remove(string input)
        {
            switch (input)
            {
                case "test-directory":
                    Directory.Delete(
                        Path.GetDirectoryName(inputs["test-assembly"])!,
                        recursive: true
                    );
                    break;
                case "worker-directory":
                    Directory.Delete(
                        Path.GetDirectoryName(inputs["worker-assembly"])!,
                        recursive: true
                    );
                    break;
                default:
                    File.Delete(inputs[input]);
                    break;
            }
        }

        /// <summary>実行の成果物を engine 自身の directory に追加する処理</summary>
        public void WriteOwnedOutput()
        {
            var results = Path.Combine(ownedDirectory, "work", "T", "test-results");
            Directory.CreateDirectory(results);
            File.WriteAllText(Path.Combine(results, "run.trx"), "results");
        }

        /// <summary>engine 自身の directory と名前が前方一致するだけの別の directory への file の追加</summary>
        public void WriteNeighbourOfOwnedDirectory()
        {
            var neighbour = ownedDirectory + "-data";
            Directory.CreateDirectory(neighbour);
            File.WriteAllText(Path.Combine(neighbour, "data.txt"), "neighbour");
        }

        /// <summary>csc の引数にもテストの出力の directory にも現れない file の追加</summary>
        public void WriteUnrelatedFile() =>
            File.WriteAllText(Path.Combine(root, "src", "README.md"), "unrelated");

        /// <summary>テスト project の directory にありテストの出力の directory の外にある source の追加</summary>
        public void WriteTestProjectSource() =>
            File.WriteAllText(
                Path.Combine(root, "tests", "CalculatorTests.cs"),
                "class CalculatorTests;"
            );

        /// <summary>一つの入力の変わった行の範囲</summary>
        public ChangedLines Changes(string input, LineRange range) =>
            new(new Dictionary<string, IReadOnlyList<LineRange>> { [inputs[input]] = [range] });

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(root, recursive: true);

        /// <summary>絶対 path かそれを現在の directory からの相対で示した path</summary>
        private static string Shown(string path, bool relative) =>
            relative ? Path.GetRelativePath(Environment.CurrentDirectory, path) : path;

        /// <summary>この環境の csc 呼び出し</summary>
        private CscInvocation Invocation(string? extraArgument)
        {
            var arguments = new List<string>
            {
                $"/reference:{inputs["reference"]}",
                $"/analyzer:{inputs["analyzer"]}",
                $"/additionalfile:{inputs["additional-file"]}",
                $"/analyzerconfig:{inputs["analyzer-config"]}",
                $"/resource:\"{inputs["resource"]}\",Target.strings",
                "/out:obj/Target.dll",
            };
            if (extraArgument is not null)
            {
                arguments.Add(extraArgument);
            }

            arguments.Add(inputs["source"]);
            arguments.Add(inputs["other-source"]);
            return new CscInvocation(
                Path.Combine(root, "src", "Target.csproj"),
                arguments,
                Path.Combine(root, "src", "obj", "Target.dll")
            );
        }
    }
}
