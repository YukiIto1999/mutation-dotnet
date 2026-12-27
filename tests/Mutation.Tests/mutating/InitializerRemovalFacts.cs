using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;
using static Mutation.Tests.Snippet;

namespace Mutation.Tests;

/// <summary>宣言側の配列初期化子とオブジェクト初期化子の除去の検査</summary>
public sealed partial class InitializerRemovalFacts
{
    /// <summary>宣言側の初期化子一件の単体編集で対象の配列だけ長さがゼロになること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Bare_array_initializers_empty_only_the_selected_local_or_field()
    {
        const string source = """
            public static class Subject
            {
                private static readonly int[] Field = { 8 };
                public static (int, int) Observe(int x)
                {
                    int[] values = { x };
                    return (values.Length, Field.Length);
                }
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var sourceOnly = new List<MutationCandidate>();
        await Assert.That(Collect(tree, model, sourceOnly).Count).IsEqualTo(0);
        await Assert.That(sourceOnly.Count).IsEqualTo(2);
        await Assert
            .That(sourceOnly.All(candidate => candidate.OperatorName == nameof(InitializerMutator)))
            .IsTrue();
        await Assert
            .That(Inspect(model.Compilation, assembly => Observe(assembly)(9)))
            .IsEqualTo((1, 1));
        var field = sourceOnly.Single(candidate => candidate.ReportTarget.ToString() == "{ 8 }");
        var local = sourceOnly.Single(candidate => candidate.ReportTarget.ToString() == "{ x }");
        await Assert.That(field.InStaticContext).IsTrue();
        await Assert.That(local.InStaticContext).IsFalse();
        await Assert
            .That(Inspect(Edit(tree, model, field), assembly => Observe(assembly)(9)))
            .IsEqualTo((1, 0));
        await Assert
            .That(Inspect(Edit(tree, model, local), assembly => Observe(assembly)(9)))
            .IsEqualTo((0, 1));
    }

    /// <summary>空の入力や成立しない単体編集を候補にしないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Required_members_and_invalid_or_empty_array_forms_do_not_make_candidates()
    {
        const string source = """
            public class BaseBox { public required int Value { get; init; } }
            public sealed class Box : BaseBox { public required int Field; }
            public sealed class Subject
            {
                private int[] empty = { };
                private int[,] rectangular = { { 1, 2 } };
                private int[] inferred = new[] { 1 };
                private int[] fixedSize = new int[2] { 1, 2 };
                private int[,] fixedRank = new int[,] { { 1, 2 } };
                private object uninitialized = new object { };
                private Box Required(int x) => new Box { Value = x, Field = x };
                private Box RequiredImplicit(int x) => new() { Value = x, Field = x };
                public int Observe(int x)
                {
                    int assigned;
                    int[] values = { assigned = x };
                    return assigned + values.Length;
                }
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var sourceOnly = new List<MutationCandidate>();
        await Assert
            .That(
                model
                    .Compilation.GetDiagnostics()
                    .Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            )
            .IsFalse();
        await Assert.That(Collect(tree, model, sourceOnly).Count).IsEqualTo(0);
        await Assert.That(sourceOnly.Count).IsEqualTo(0);
    }

    /// <summary>後続のトップレベル文の確定代入を崩さない配列初期化子の編集</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Top_level_arrays_preserve_definite_assignment_across_statements()
    {
        const string source = """
            int x = 9;
            int[] eligible = { x };
            int assigned;
            int[] ineligible = { assigned = x };
            System.Console.WriteLine(eligible.Length + ineligible.Length + assigned);
            """;
        var tree = CSharpSyntaxTree.ParseText(source);
        var compilation = CSharpCompilation.Create(
            "TopLevelInitializers",
            [tree],
            Snippet.References,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication)
        );
        var model = compilation.GetSemanticModel(tree);
        var sourceOnly = new List<MutationCandidate>();
        await Assert.That(Collect(tree, model, sourceOnly).Count).IsEqualTo(0);
        var candidate = sourceOnly.Single();
        await Assert.That(candidate.ReportTarget.ToString()).IsEqualTo("{ x }");
        await Assert
            .That(
                Edit(tree, model, candidate)
                    .GetDiagnostics()
                    .Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            )
            .IsFalse();
    }

    /// <summary>既定の登録名から選んだ初期化子の変異候補</summary>
    /// <param name="tree">初期化子を含む構文木</param>
    /// <param name="model">初期化子の意味解析</param>
    /// <param name="sourceOnly">単体編集を必要とする候補の収集先</param>
    /// <returns>式に織り込める候補の列</returns>
    private static IReadOnlyList<MutationCandidate> Collect(
        SyntaxTree tree,
        SemanticModel model,
        List<MutationCandidate> sourceOnly
    ) =>
        CandidateCollector.Collect(
            tree.GetRoot(),
            model,
            CandidateCollector.OperatorsFor([nameof(InitializerMutator)]),
            MutationPolicy.Everything,
            sourceOnly
        );

    /// <summary>公開された編集を元のソースへ適用して再解析したコンパイル</summary>
    /// <param name="tree">候補を含む元の構文木</param>
    /// <param name="model">元のソースの意味解析</param>
    /// <param name="candidate">単独で適用する候補</param>
    /// <returns>編集後のソースのコンパイル</returns>
    private static Compilation Edit(
        SyntaxTree tree,
        SemanticModel model,
        MutationCandidate candidate
    )
    {
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var original = tree.GetText().ToString();
        return model.Compilation.ReplaceSyntaxTree(
            tree,
            CSharpSyntaxTree.ParseText(original[..patch.Start] + patch.Text + original[patch.End..])
        );
    }

    /// <summary>初期化後の値と副作用を返す静的メソッド</summary>
    /// <param name="assembly">観測対象の生成物</param>
    /// <returns>初期化する値を引数に取る観測処理</returns>
    private static Func<int, (int, int)> Observe(Assembly assembly) =>
        assembly.GetType("Subject")!.GetMethod("Observe")!.CreateDelegate<Func<int, (int, int)>>();
}
