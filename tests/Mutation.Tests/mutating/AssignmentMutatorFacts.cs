using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>代入演算子の置換候補の検査</summary>
public sealed class AssignmentMutatorFacts
{
    /// <summary>複合代入の同系統への残り二方向の置換候補の集合</summary>
    /// <param name="original">変異元の複合代入演算子</param>
    /// <param name="first">一つ目の代入候補</param>
    /// <param name="second">二つ目の代入候補</param>
    [Test]
    [Arguments("&=", "|=", "^=")]
    [Arguments("|=", "&=", "^=")]
    [Arguments("^=", "&=", "|=")]
    [Arguments("<<=", ">>=", ">>>=")]
    [Arguments(">>=", "<<=", ">>>=")]
    [Arguments(">>>=", "<<=", ">>=")]
    public async Task Compound_assignments_generate_both_other_directions(
        string original,
        string first,
        string second
    )
    {
        var candidates = Snippet
            .Collect($"class C {{ void Update(int[] a, int b) {{ a[0] {original} b; }} }}")
            .Where(candidate => candidate.OperatorName == nameof(AssignmentMutator))
            .ToArray();

        await Assert.That(candidates.Length).IsEqualTo(2);
        await Assert
            .That(candidates.Select(candidate => candidate.ReplacementText).ToArray())
            .IsEquivalentTo([$"a[0] {first} b", $"a[0] {second} b"]);
        await Assert.That(candidates.All(CandidatePatch.ReparsesIdentically)).IsTrue();
    }

    /// <summary>組み込みの符号なし入力に対する等価な右シフト代入の排除</summary>
    [Test]
    public async Task Unsigned_assignment_does_not_duplicate_right_shift_behavior()
    {
        const string source =
            "class C { uint Shift(uint value, int amount) => value >>>= amount; }";
        var candidate = Snippet
            .Collect(source)
            .Single(c => c.OperatorName == nameof(AssignmentMutator));

        await Assert.That(candidate.ReplacementText).IsEqualTo("value <<= amount");
    }

    /// <summary>対応する演算子が未定義の複合代入候補の排除</summary>
    [Test]
    public async Task User_defined_assignment_requires_a_bindable_replacement()
    {
        const string source =
            "class C { public static C operator &(C a, C b) => a; C Update(C a, C b) => a &= b; }";

        await Assert
            .That(
                Snippet
                    .Collect(source)
                    .Any(candidate => candidate.OperatorName == nameof(AssignmentMutator))
            )
            .IsFalse();
    }

    /// <summary>イベントの初期化と動的に束縛される代入は変えず、通常の delegate の初期化だけを置換すること</summary>
    [Test]
    public async Task Dynamic_updates_and_event_initialization_are_not_assignment_swaps()
    {
        const string source = """
            using System;
            class C
            {
                event Action Changed;
                Action callback;
                void Update(Action handler, dynamic counter)
                {
                    Changed ??= handler;
                    callback ??= handler;
                    counter += 1;
                }
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var assignments = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<AssignmentExpressionSyntax>();
        var op = new AssignmentMutator();
        var candidate = assignments
            .SelectMany(assignment => op.Candidates(assignment, model))
            .Single();
        await Assert.That(candidate.ReplacementText).IsEqualTo("callback = handler");
    }

    /// <summary>文字列と参照型の null 合体代入を単純代入にしたソースと束縛</summary>
    /// <param name="type">null 許容の代入先の参照型</param>
    [Test]
    [Arguments("string")]
    [Arguments("D")]
    public async Task Reference_coalescing_assignment_renders_an_exact_simple_assignment(
        string type
    )
    {
        var source =
            $"#nullable enable\nclass D {{ }} class C {{ {type}? Store({type}?[] a, int i, {type}? b) => a[i] ??= b; }}";
        var (tree, model) = Snippet.Parse(source);
        var target = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Single();
        var replacement = new AssignmentMutator().Candidates(target, model).Single();
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(replacement)).Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];
        var mutatedTree = CSharpSyntaxTree.ParseText(mutated);
        var mutatedModel = model
            .Compilation.ReplaceSyntaxTree(tree, mutatedTree)
            .GetSemanticModel(mutatedTree);
        var assignment = (await mutatedTree.GetRootAsync())
            .DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Single();

        await Assert.That(mutated).IsEqualTo(source.Replace("??=", "=", StringComparison.Ordinal));
        await Assert
            .That(mutatedModel.GetOperation(assignment) is ISimpleAssignmentOperation)
            .IsTrue();
        await Assert
            .That(
                mutatedModel
                    .GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .ToArray()
            )
            .IsEmpty();
    }

    /// <summary>nullable 値型の代入後に異なる overload を選ぶ候補の単体経路への分離</summary>
    [Test]
    public async Task Value_coalescing_assignment_with_an_overload_change_is_source_only()
    {
        const string source = """
            class C
            {
                static int Select(int value) => 1;
                static int Select(int? value) => 2;
                static int Overload(int? value) => Select(value ??= 7);
                static int RequiresInt(int? value) => value ??= 7;
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        List<MutationCandidate> sourceOnly = [];
        var root = await tree.GetRootAsync();
        var fast = CandidateCollector.Collect(
            root,
            model,
            [new AssignmentMutator()],
            MutationPolicy.Everything,
            sourceOnly
        );
        var candidate = sourceOnly.Single();
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var mutated = source[..patch.Start] + patch.Text + source[patch.End..];
        var mutatedTree = CSharpSyntaxTree.ParseText(mutated);
        var mutatedModel = model
            .Compilation.ReplaceSyntaxTree(tree, mutatedTree)
            .GetSemanticModel(mutatedTree);
        var originalCall = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var mutatedCall = (await mutatedTree.GetRootAsync())
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single();
        var originalMethod = (IMethodSymbol)model.GetSymbolInfo(originalCall).Symbol!;
        var mutatedMethod = (IMethodSymbol)mutatedModel.GetSymbolInfo(mutatedCall).Symbol!;

        await Assert
            .That(mutated)
            .IsEqualTo(
                source.Replace("Select(value ??= 7)", "Select(value = 7)", StringComparison.Ordinal)
            );
        await Assert.That(fast).IsEmpty();
        await Assert
            .That(CandidateCollector.SchemataExclusion(candidate, model))
            .IsEqualTo("expression-binding");
        await Assert
            .That(originalMethod.Parameters[0].Type.SpecialType)
            .IsEqualTo(SpecialType.System_Int32);
        await Assert
            .That(mutatedMethod.Parameters[0].Type.OriginalDefinition.SpecialType)
            .IsEqualTo(SpecialType.System_Nullable_T);
    }

    /// <summary>単純代入への置換後に代入先と右辺を一度ずつ評価すること</summary>
    [Test]
    public async Task Coalescing_assignment_does_not_repeat_the_index_or_right_operand()
    {
        const string source = """
            #nullable enable
            using System;
            public static class C
            {
                public static string? Store(string?[] a, Func<int> index, Func<string?> value) => a[index()] ??= value();
            }
            """;
        var id = Snippet
            .Collect(source)
            .Select((candidate, id) => (candidate, id))
            .Single(pair => pair.candidate.OperatorName == nameof(AssignmentMutator))
            .id;
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!.GetMethod("Activate")!;
        var store = assembly.GetType("C")!.GetMethod("Store")!;
        string?[] target = ["old"];
        var indexCalls = 0;
        var valueCalls = 0;
        Func<int> index = () => indexCalls++;
        Func<string?> value = () =>
        {
            valueCalls++;
            return "new";
        };

        await Assert.That((string?)store.Invoke(null, [target, index, value])).IsEqualTo("old");
        await Assert.That((indexCalls, valueCalls)).IsEqualTo((1, 0));
        indexCalls = 0;
        control.Invoke(null, [id, long.MaxValue]);
        try
        {
            await Assert.That((string?)store.Invoke(null, [target, index, value])).IsEqualTo("new");
            await Assert.That(target[0]).IsEqualTo("new");
            await Assert.That((indexCalls, valueCalls)).IsEqualTo((1, 1));
        }
        finally
        {
            control.Invoke(null, [-1, long.MaxValue]);
        }
    }
}
