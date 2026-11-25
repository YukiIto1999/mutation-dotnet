using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>実際のコンパイルによる変異成果物の成功と失敗の検査</summary>
public sealed class SchemataCompilerFacts
{
    /// <summary>成功の成果物が元の挙動を実行できることの検査</summary>
    /// <returns>書き出した assembly の実行結果の検査</returns>
    [Test]
    public async Task Successful_compilation_produces_an_executable_original_path()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-compile");
        try
        {
            var target = Target("public static class Number { public static int Value() => 7; }", directory.FullName);

            var outcome = await SchemataCompiler.CompileAsync(target, directory.FullName, MutationPolicy.Everything);

            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            var assembly = System.Reflection.Assembly.Load(await File.ReadAllBytesAsync(artifact!.MutatedAssemblyPath!));
            var control = assembly.GetType($"{MutantSwitchSource.Namespace}.{MutantSwitchSource.ClassName}")!;
            control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
            var value = assembly.GetType("Number")!.GetMethod("Value")!.Invoke(null, null);
            await Assert.That(value).IsEqualTo(7);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>部分型の静的フィールドが元のコンパイル順で観測する値の検査</summary>
    /// <returns>無変異の assembly から読み取った初期値の検査</returns>
    [Test]
    public async Task Partial_type_initialization_uses_compiler_order_not_candidate_order()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-partial");
        try
        {
            var target = Target("public partial class Pair { public static readonly int Copy = Seed; }", directory.FullName);
            var copy = target.SourceTrees.Single();
            var seed = CSharpSyntaxTree.ParseText(
                "public partial class Pair { public static readonly int Seed = 7; }", target.ParseOptions,
                path: Path.Combine(directory.FullName, "Seed.cs"));
            target = target with
            {
                OriginalCompilation = target.OriginalCompilation.RemoveAllSyntaxTrees().AddSyntaxTrees(seed, copy),
                SourceTrees = [copy, seed],
            };

            var outcome = await SchemataCompiler.CompileAsync(target, directory.FullName, MutationPolicy.Everything);
            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            var assembly = System.Reflection.Assembly.Load(await File.ReadAllBytesAsync(artifact!.MutatedAssemblyPath!));
            await Assert.That(assembly.GetType("Pair")!.GetField("Copy")!.GetValue(null)).IsEqualTo(7);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>解決できない元ソースから有効な成果物を装わず診断材料を返すことの検査</summary>
    /// <returns>コンパイラ診断とソースを参照できる失敗の検査</returns>
    [Test]
    public async Task Compiler_errors_publish_diagnostics_and_sources_instead_of_an_assembly()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-failed");
        try
        {
            var target = Target("public static class Broken { public static int Value() => missing; }", directory.FullName);
            const string generatedSource = "internal class GeneratedHelper { }";
            var generated = CSharpSyntaxTree.ParseText(generatedSource, target.ParseOptions);
            target = target with { OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(generated) };

            var outcome = await SchemataCompiler.CompileAsync(target, directory.FullName, MutationPolicy.Everything);

            await Assert.That(outcome.IsFailed(out var failed, out _)).IsTrue();
            await Assert.That(failed.Failure is PipelineFailure.CompileFailed).IsTrue();
            var diagnostics = ((PipelineFailure.CompileFailed)failed.Failure).Diagnostics;
            await Assert.That(diagnostics).Contains("CS0103");
            await Assert.That(diagnostics).Contains(Path.Combine(directory.FullName, "failed-sources"));
            await Assert.That(File.Exists(Path.Combine(directory.FullName, "failed-sources", "Subject.cs"))).IsTrue();
            var sources = Directory.GetFiles(Path.Combine(directory.FullName, "failed-sources"))
                .Select(File.ReadAllText);
            await Assert.That(sources).Contains(generatedSource);
            await Assert.That(File.Exists(Path.Combine(directory.FullName, "Subject.dll"))).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>単体編集の後続行に生じる警告を対象 project の設定で判定する検査</summary>
    /// <returns>同一の変異を警告とエラーに設定した場合の実行経路の検査</returns>
    [Test]
    public async Task A_body_guard_is_not_a_schema_kill_when_the_ordinary_project_rejects_its_unreachable_statement()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-admission");
        try
        {
            const string source = "public class Number { public static int Value(int n) { return n + 1; } }";
            var target = Target(source, directory.FullName);
            await File.WriteAllTextAsync(target.SourceTrees.Single().FilePath, source);
            var policy = new MutationPolicy(MutationScope.FromPatterns([]), null, new HashSet<string>(), new HashSet<string>())
            {
                Operators = ["MethodBodyNullifier"],
            };
            var allowed = await MutationNumbering.CollectAsync(target, policy);
            var key = allowed.Mutants.Single().ReferenceKey;
            await Assert.That(key).IsNotNull();
            await Assert.That(allowed.SourceOnly).IsEmpty();

            var rejecting = CSharpCommandLineParser.Default.Parse(
                ["/target:library", "/warnaserror:0162", "/out:Subject.dll"], directory.FullName, sdkDirectory: null);
            var refused = await MutationNumbering.CollectAsync(target with { Arguments = rejecting }, policy);
            await Assert.That(refused.Mutants).IsEmpty();
            await Assert.That(refused.SourceOnly.Single().ReferenceKey).IsEqualTo(key);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>独立した出力先を持つコンパイル入力の組み立て</summary>
    /// <param name="source">成功またはコンパイラ診断を生じる対象ソース</param>
    /// <param name="directory">検査が所有する出力先</param>
    /// <returns>同じ source と参照を持つ元コンパイル付きの入力</returns>
    private static LoadedTarget Target(string source, string directory)
    {
        var options = CSharpParseOptions.Default;
        var tree = CSharpSyntaxTree.ParseText(source, options, path: Path.Combine(directory, "Subject.cs"));
        var arguments = CSharpCommandLineParser.Default.Parse(
            ["/target:library", "/out:Subject.dll"], directory, sdkDirectory: null);
        var compilation = CSharpCompilation.Create(
            $"CompilerFacts{Guid.NewGuid():N}", [tree], Snippet.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return new LoadedTarget(arguments, compilation, [tree], options, Path.Combine(directory, "Subject.dll"));
    }
}
