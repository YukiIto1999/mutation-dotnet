using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>三項演算子を置けない文脈での候補の形と compile 可否の検査</summary>
public sealed class StatementContextFacts
{
    /// <summary>対象外の文書にある高速経路と単体の候補にはどちらにも番号を振らないこと</summary>
    [Test]
    public async Task Numbering_skips_both_kinds_of_mutants_outside_the_file_scope()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var target = SchemataCompilerFacts.Target("class C { bool M() => true; }", root);
        var excluded = CSharpSyntaxTree.ParseText(
            "class D { const bool Flag = false; bool Read() => false; }",
            target.ParseOptions,
            path: Path.Combine(root, "Excluded.cs")
        );
        target = target with
        {
            OriginalCompilation = target.OriginalCompilation.AddSyntaxTrees(excluded),
            SourceTrees = [excluded, .. target.SourceTrees],
        };
        var policy = new MutationPolicy(
            MutationScope.FromPatterns(["Subject.cs"]),
            null,
            new HashSet<string>(),
            new HashSet<string>()
        );
        var result = await MutationNumbering.CollectAsync(target, policy);
        var mutant = result.Mutants.Single();
        await Assert.That((mutant.Id.Value, mutant.Original)).IsEqualTo((0, "true"));
        await Assert.That(result.SourceOnly).IsEmpty();
    }

    /// <summary>for の incrementor 変異が for 文全体の置換になり compile できること</summary>
    [Test]
    public async Task For_incrementor_mutations_become_statement_swaps_on_the_loop()
    {
        var source = """
            namespace Sample;
            public static class Loops
            {
                public static int Count(int n) { var c = 0; for (var i = 0; i < n; i++) { c += 1; } return c; }
            }
            """;
        var candidates = Snippet.Collect(source);
        var stepSwap = candidates.Single(c => c.ReplacementText == "i--");
        await Assert.That(stepSwap).IsTypeOf<MutationCandidate.StatementSwap>();
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var loops = assembly.GetType("Sample.Loops")!;
        await Assert.That((int)loops.GetMethod("Count")!.Invoke(null, [3])!).IsEqualTo(3);
    }

    /// <summary>式文の変異が文の置換になること</summary>
    [Test]
    public async Task Expression_statement_mutations_become_statement_swaps()
    {
        var candidates = Snippet.Collect("class C { int n; void M() { n += 2; } }");
        var swap = candidates.Single(c => c.OperatorName == "AssignmentMutator");
        await Assert.That(swap).IsTypeOf<MutationCandidate.StatementSwap>();
    }

    /// <summary>void の式本体 member の変異が本体を block に開く候補になり compile できること</summary>
    [Test]
    public async Task Void_arrow_bodies_become_arrow_swaps_and_still_compile()
    {
        var source = """
            namespace Sample;
            public class Counter
            {
                public int Value;
                public void Bump() => Value += 2;
                public int Read() => Value + 0;
            }
            """;
        var candidates = Snippet.Collect(source);
        var bump = candidates.Single(c => c.ReplacementText == "Value -= 2");
        await Assert.That(bump).IsTypeOf<MutationCandidate.VoidArrowSwap>();
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var counter = Activator.CreateInstance(assembly.GetType("Sample.Counter")!)!;
        counter.GetType().GetMethod("Bump")!.Invoke(counter, []);
        await Assert
            .That((int)counter.GetType().GetField("Value")!.GetValue(counter)!)
            .IsEqualTo(2);
    }

    /// <summary>void delegate へ変換される lambda の式本体の変異が block 化され compile できること</summary>
    [Test]
    public async Task Void_lambda_bodies_are_opened_into_blocks()
    {
        var source = """
            namespace Sample;
            public static class Runner
            {
                public static int Run() { var total = 0; System.Action step = () => total += 5; step(); return total; }
            }
            """;
        var candidates = Snippet.Collect(source);
        var lambdaSwap = candidates.Single(c => c.ReplacementText == "total -= 5");
        await Assert.That(lambdaSwap).IsTypeOf<MutationCandidate.VoidArrowSwap>();
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        await Assert
            .That((int)assembly.GetType("Sample.Runner")!.GetMethod("Run")!.Invoke(null, [])!)
            .IsEqualTo(5);
    }

    /// <summary>値を返さない式本体の宣言と async lambda と for の initializer にある代入の変異を文の形で織り込んでその代入だけを変えること</summary>
    /// <param name="member">
    /// 代入を式の位置に持つ宣言
    /// Run が返すのは 10 から始まる Value へ 3 を足した値
    /// </param>
    /// <param name="shape">候補の形</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(
        "Subject(int n) => Value += n; public static int Run() => new Subject(3).Value;",
        nameof(MutationCandidate.VoidArrowSwap)
    )]
    [Arguments(
        "int Next { set => Value += value; } public static int Run() => new Subject { Next = 3 }.Value;",
        nameof(MutationCandidate.VoidArrowSwap)
    )]
    [Arguments(
        "async Task Add(int n) => Value += n; public static int Run() { var s = new Subject(); s.Add(3).Wait(); return s.Value; }",
        nameof(MutationCandidate.VoidArrowSwap)
    )]
    [Arguments(
        "public static int Run() { var s = new Subject(); Func<int, Task> add = async n => s.Value += n; add(3).Wait(); return s.Value; }",
        nameof(MutationCandidate.VoidArrowSwap)
    )]
    [Arguments(
        "public static int Run() { var s = new Subject(); for (s.Value += 3; ;) { return s.Value; } }",
        nameof(MutationCandidate.StatementSwap)
    )]
    public async Task Assignments_without_a_value_context_are_woven_as_statements(
        string member,
        string shape
    )
    {
        var source = $$"""
            using System;
            using System.Threading.Tasks;
            public class Subject
            {
                public int Value = 10;
                {{(
                member.StartsWith("Subject(", StringComparison.Ordinal)
                    ? ""
                    : "public Subject() { }"
            )}}
                {{(
                member.StartsWith("Subject(", StringComparison.Ordinal) ? "public " : ""
            )}}{{member}}
            }
            """;
        var candidates = Snippet.Collect(source);
        var (candidate, id) = candidates
            .Select((candidate, id) => (candidate, id))
            .Single(pair =>
                pair.candidate.ReplacementText.Contains("-=", StringComparison.Ordinal)
            );
        await Assert.That(candidate.GetType().Name).IsEqualTo(shape);

        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var activate = assembly.GetType("MutationInjected.MutantSwitch")!.GetMethod("Activate")!;
        var run = assembly.GetType("Subject")!.GetMethod("Run")!;
        var values = new[] { -1, id }
            .Select(active =>
            {
                activate.Invoke(null, [active, long.MaxValue]);
                return (int)run.Invoke(null, [])!;
            })
            .ToArray();
        await Assert
            .That(values)
            .IsEquivalentTo([13, 7], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }
}
