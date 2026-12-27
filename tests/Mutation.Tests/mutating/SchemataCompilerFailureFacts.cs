using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変異に帰せない compile error と書き出せない出力での、単体の経路への退避と診断材料の保存の検査</summary>
public sealed class SchemataCompilerFailureFacts
{
    /// <summary>変異に帰せない compile error では、どの変異もコンパイルできないとは判定せず、全て単体のソースでの判定へ回すことの検査</summary>
    /// <returns>変異の行き先と理由の検査</returns>
    [Test]
    public async Task An_error_no_mutant_causes_leaves_every_mutant_to_its_own_source()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-taken");
        try
        {
            var target = SchemataCompilerFacts.Target(
                "public static class Number { public static int Double(int value) => value * 2; }",
                directory.FullName
            );
            var taken = CSharpSyntaxTree.ParseText(
                $"namespace {MutantSwitchSource.Namespace} {{ public static class {MutantSwitchSource.ClassName} {{ }} }}",
                target.ParseOptions
            );
            target = target with
            {
                OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(taken),
            };

            var outcome = await SchemataCompiler.CompileAsync(
                target,
                directory.FullName,
                MutationPolicy.Everything
            );

            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            await Assert.That(artifact!.Assembly).IsNull();
            await Assert.That(artifact.Mutants).IsEmpty();
            await Assert.That(artifact.SourceOnly).IsNotEmpty();
            await Assert.That(artifact.SchemataFailure!).Contains("CS0101");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>DLL を書けないときは単体の経路へ回し、名前のない生成文書も一つずつ診断用に保存すること</summary>
    [Test]
    public async Task An_output_collision_preserves_every_generated_source_for_diagnosis()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-collision");
        try
        {
            var target = SchemataCompilerFacts.Target(
                "class C { int Sum(int a, int b) => a + b; }",
                directory.FullName
            );
            var first = CSharpSyntaxTree.ParseText("class First { }", target.ParseOptions);
            var second = CSharpSyntaxTree.ParseText("class Second { }", target.ParseOptions);
            target = target with
            {
                OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(first, second),
            };
            Directory.CreateDirectory(target.OriginalOutputPath);

            var outcome = await SchemataCompiler.CompileAsync(
                target,
                directory.FullName,
                MutationPolicy.Everything
            );

            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            await Assert.That(artifact!.Assembly).IsNull();
            await Assert.That(artifact.SourceOnly.Single().Replacement).IsEqualTo("a - b");
            await Assert.That(artifact.SchemataFailure!).Contains("emit");
            await Assert.That(artifact.SchemataFailure!).Contains("Subject.dll");
            var dump = Path.Combine(directory.FullName, "failed-sources");
            await Assert
                .That(await File.ReadAllTextAsync(Path.Combine(dump, "generated.cs")))
                .IsEqualTo("class First { }");
            await Assert
                .That(await File.ReadAllTextAsync(Path.Combine(dump, "generated.1.cs")))
                .IsEqualTo("class Second { }");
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
            var target = SchemataCompilerFacts.Target(
                "public static class Broken { public static int Value() => missing; }",
                directory.FullName
            );
            const string generatedSource = "internal class GeneratedHelper { }";
            var generated = CSharpSyntaxTree.ParseText(generatedSource, target.ParseOptions);
            target = target with
            {
                OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(generated),
            };

            var outcome = await SchemataCompiler.CompileAsync(
                target,
                directory.FullName,
                MutationPolicy.Everything
            );

            await Assert.That(outcome.IsFailed(out var failed, out _)).IsTrue();
            await Assert.That(failed.Failure is PipelineFailure.CompileFailed).IsTrue();
            var diagnostics = ((PipelineFailure.CompileFailed)failed.Failure).Diagnostics;
            await Assert.That(diagnostics).Contains("CS0103");
            await Assert
                .That(diagnostics)
                .Contains(Path.Combine(directory.FullName, "failed-sources"));
            await Assert
                .That(File.Exists(Path.Combine(directory.FullName, "failed-sources", "Subject.cs")))
                .IsTrue();
            var sources = Directory
                .GetFiles(Path.Combine(directory.FullName, "failed-sources"))
                .Select(File.ReadAllText);
            await Assert.That(sources).Contains(generatedSource);
            await Assert
                .That(File.Exists(Path.Combine(directory.FullName, "Subject.dll")))
                .IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
