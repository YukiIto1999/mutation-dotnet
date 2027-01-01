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
            var target = Target(
                "public static class Number { public static int Value() => 7; }",
                directory.FullName
            );

            var outcome = await SchemataCompiler.CompileAsync(
                target,
                directory.FullName,
                MutationPolicy.Everything
            );

            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            var assembly = System.Reflection.Assembly.Load(
                await File.ReadAllBytesAsync(artifact!.Assembly!.Path)
            );
            var control = assembly.GetType(
                $"{MutantSwitchSource.Namespace}.{MutantSwitchSource.ClassName}"
            )!;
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
            var target = Target(
                "public partial class Pair { public static readonly int Copy = Seed; }",
                directory.FullName
            );
            var copy = target.SourceTrees.Single();
            var seed = CSharpSyntaxTree.ParseText(
                "public partial class Pair { public static readonly int Seed = 7; }",
                target.ParseOptions,
                path: Path.Combine(directory.FullName, "Seed.cs")
            );
            target = target with
            {
                OriginalCompilation = target
                    .OriginalCompilation.RemoveAllSyntaxTrees()
                    .AddSyntaxTrees(seed, copy),
                SourceTrees = [copy, seed],
            };

            var outcome = await SchemataCompiler.CompileAsync(
                target,
                directory.FullName,
                MutationPolicy.Everything
            );
            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            var assembly = System.Reflection.Assembly.Load(
                await File.ReadAllBytesAsync(artifact!.Assembly!.Path)
            );
            await Assert
                .That(assembly.GetType("Pair")!.GetField("Copy")!.GetValue(null))
                .IsEqualTo(7);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 変異させない文書の static 初期化から変異へ届く実行も初期化への帰属と見分けること
    /// 帰属を必要としない走査では計装しないこと
    /// </summary>
    /// <param name="aggregate">個別テストや初期化への帰属を必要としない走査か</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_document_without_mutants_tracks_its_static_initializers_unless_only_the_whole_run_counts(
        bool aggregate
    )
    {
        var directory = Directory.CreateTempSubdirectory("schemata-static");
        try
        {
            var target = Target(
                "public static class Number { public static int Double(int value) => value * 2; }",
                directory.FullName
            );
            var generated = CSharpSyntaxTree.ParseText(
                "public static class Table { public static readonly int[] Values = { Number.Double(1) }; }",
                target.ParseOptions,
                path: Path.Combine(directory.FullName, "Table.g.cs")
            );
            target = target with
            {
                OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(generated),
                AggregateCoverageOnly = aggregate,
            };

            var outcome = await SchemataCompiler.CompileAsync(
                target,
                directory.FullName,
                MutationPolicy.Everything
            );

            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            var assembly = System.Reflection.Assembly.Load(
                await File.ReadAllBytesAsync(artifact!.Assembly!.Path)
            );
            var control = assembly.GetType(
                $"{MutantSwitchSource.Namespace}.{MutantSwitchSource.ClassName}"
            )!;
            control.GetMethod("StartCoverage")!.Invoke(null, null);
            _ = assembly.GetType("Table")!.GetField("Values")!.GetValue(null);
            await Assert
                .That(
                    (int[])
                        control
                            .GetMethod(aggregate ? "DrainStaticHits" : "DrainHits")!
                            .Invoke(null, null)!
                )
                .IsEmpty();
            await Assert
                .That(
                    (int[])
                        control
                            .GetMethod(aggregate ? "DrainHits" : "DrainStaticHits")!
                            .Invoke(null, null)!
                )
                .IsNotEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>独立した出力先を持つコンパイル入力の組み立て</summary>
    /// <param name="source">成功かコンパイラ診断を生じる対象ソース</param>
    /// <param name="directory">検査が所有する出力先</param>
    /// <returns>同じ source と参照を持つ元コンパイル付きの入力</returns>
    internal static LoadedTarget Target(string source, string directory)
    {
        var options = CSharpParseOptions.Default;
        var tree = CSharpSyntaxTree.ParseText(
            source,
            options,
            path: Path.Combine(directory, "Subject.cs")
        );
        var arguments = CSharpCommandLineParser.Default.Parse(
            ["/target:library", "/out:Subject.dll"],
            directory,
            sdkDirectory: null
        );
        var compilation = CSharpCompilation.Create(
            $"CompilerFacts{Guid.NewGuid():N}",
            [tree],
            Snippet.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        return new LoadedTarget(
            arguments,
            compilation,
            [tree],
            options,
            Path.Combine(directory, "Subject.dll")
        );
    }
}
