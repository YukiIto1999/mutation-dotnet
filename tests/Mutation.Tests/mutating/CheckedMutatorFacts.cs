using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>checked 式の除去の生成条件の検査</summary>
public sealed class CheckedMutatorFacts
{
    private const string Source = """
        public static class C
        {
            public static int Add(int a, int b) => checked(a + b);
            public static int Narrow(long value) => checked((int)value);
            public static int Plain(int a) => checked(a);
            public static int Constant() => checked(1 + 2);
            public static int Nested(int a, int b) => checked(checked(a + b) * 2);
            public static int Block(int a, int b) { checked { return checked(a + b); } }
            public static int Unchecked(int a, int b) => unchecked(a + b);
        }
        """;

    /// <summary>外側が検査しない文脈で、検査する演算を持つ checked だけの除去</summary>
    [Test]
    public async Task Checked_expressions_are_unwrapped_only_where_checking_changes()
    {
        var removals = Snippet
            .Collect(Source)
            .Where(c => c.OperatorName == "CheckedMutator")
            .ToArray();

        await Assert
            .That(removals.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["(a + b)", "((int)value)", "(checked(a + b) * 2)"]);
        await Assert
            .That(
                CandidatePatch
                    .Source(removals[0])
                    .Contains(
                        "public static int Add(int a, int b) => (a + b);",
                        StringComparison.Ordinal
                    )
            )
            .IsTrue();
        await Assert
            .That(
                removals
                    .Where(c => !CandidatePatch.ReparsesIdentically(c))
                    .Select(c => c.ReplacementText)
                    .ToArray()
            )
            .IsEmpty();
    }

    /// <summary>project 全体が桁あふれを検査するときの除去の抑止</summary>
    [Test]
    public async Task Checked_expressions_are_kept_when_the_project_checks_overflow()
    {
        var tree = CSharpSyntaxTree.ParseText(Source);
        var compilation = CSharpCompilation.Create(
            "CheckedProject",
            [tree],
            Snippet.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, checkOverflow: true)
        );
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            compilation.GetSemanticModel(tree),
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything
        );

        await Assert.That(candidates.Any(c => c.OperatorName == "CheckedMutator")).IsFalse();
    }

    /// <summary>除去した変異の compile と桁あふれの例外の消失</summary>
    [Test]
    public async Task Unwrapped_checked_expression_wraps_instead_of_throwing()
    {
        var id = Snippet
            .Collect(Source)
            .Select((candidate, index) => (candidate, index))
            .First(pair => pair.candidate.OperatorName == "CheckedMutator")
            .index;
        var (assembly, _) = Snippet.EmitWithSchemata(Source);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        var add = assembly.GetType("C")!.GetMethod("Add")!;

        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            add.Invoke(null, [int.MaxValue, 1])
        );
        await Assert.That(error.InnerException is OverflowException).IsTrue();
        control.GetMethod("Activate")!.Invoke(null, [id, long.MaxValue]);
        await Assert.That((int)add.Invoke(null, [int.MaxValue, 1])!).IsEqualTo(int.MinValue);
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
    }
}
