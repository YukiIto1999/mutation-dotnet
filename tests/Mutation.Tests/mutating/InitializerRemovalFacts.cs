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
    /// <summary>構築引数の評価とコンストラクターと初期化子を区別する観測対象</summary>
    private const string ObjectSource = """
        public static class Subject
        {
            private sealed class Box
            {
                public int Value { get; init; }
                public Box() : this(2) { }
                public Box(int seed) => Value = Step(seed);
            }

            private static int trace;
            private static int Step(int value)
            {
                trace = trace * 10 + value;
                return value;
            }

            private static Box Explicit(int x) => new Box { Value = Step(x) };
            private static Box Implicit(int x) => new(Step(1) + 2) { Value = Step(x) };
            private static int Read(Box box) => box.Value;
            public static int Argument(int x) => Read(new() { Value = x });
            public static (int, int) Observe(int x)
            {
                trace = 0;
                Box box = x < 0 ? Explicit(-x) : Implicit(x);
                return (box.Value, trace);
            }
        }
        """;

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

    /// <summary>初期化子の除去後も構築引数とコンストラクターを順に一度だけ評価すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Object_removal_preserves_construction_in_source_and_schemata()
    {
        var (tree, model) = Snippet.Parse(ObjectSource);
        var sourceOnly = new List<MutationCandidate>();
        var candidates = Collect(tree, model, sourceOnly);
        await Assert.That(candidates.Count).IsEqualTo(2);
        await Assert.That(sourceOnly.Count).IsEqualTo(1);
        var argument = sourceOnly.Single();
        await Assert.That(argument.ReportTarget.ToString()).IsEqualTo("new() { Value = x }");
        await Assert
            .That(Inspect(model.Compilation, assembly => Argument(assembly)(9)))
            .IsEqualTo(9);
        await Assert
            .That(Inspect(Edit(tree, model, argument), assembly => Argument(assembly)(9)))
            .IsEqualTo(2);
        await Assert
            .That(Inspect(Edit(tree, model, candidates[0]), assembly => Observe(assembly)(-9)))
            .IsEqualTo((2, 2));
        await Assert
            .That(Inspect(Edit(tree, model, candidates[1]), assembly => Observe(assembly)(9)))
            .IsEqualTo((3, 13));

        var numbered = candidates.Select((candidate, id) => (id, candidate)).ToArray();
        var rewritten = SchemataRewriter.Rewrite(
            await tree.GetRootAsync(),
            numbered,
            new HashSet<int>()
        );
        var compilation = model
            .Compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options))
            .AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(MutantSwitchSource.Render(candidates.Count, "Subject"))
            );
        var results = Inspect(
            compilation,
            assembly =>
            {
                var activate = assembly
                    .GetType("MutationInjected.MutantSwitch")!
                    .GetMethod("Activate")!
                    .CreateDelegate<Action<int, long>>();
                var observe = Observe(assembly);
                activate(-1, long.MaxValue);
                var baseline = (observe(-9), observe(9));
                activate(0, long.MaxValue);
                var explicitOnly = (observe(-9), observe(9));
                activate(1, long.MaxValue);
                return (baseline, explicitOnly, (observe(-9), observe(9)));
            }
        );
        await Assert
            .That(results)
            .IsEqualTo((((9, 29), (9, 139)), ((2, 2), (9, 139)), ((9, 29), (3, 13))));
    }

    /// <summary>必須メンバーの初期化が構築時に完結していれば初期化子を省略できること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_constructor_that_sets_required_members_can_keep_its_value()
    {
        const string source = """
            public sealed class Subject
            {
                public required int Value { get; init; }
                [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
                public Subject(int seed) => Value = seed;
                public static int Argument(int x) { Subject value = new(7) { Value = x }; return value.Value; }
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var sourceOnly = new List<MutationCandidate>();
        var candidate = Collect(tree, model, sourceOnly).Single();
        await Assert.That(sourceOnly.Count).IsEqualTo(0);
        await Assert
            .That(Inspect(model.Compilation, assembly => Argument(assembly)(9)))
            .IsEqualTo(9);
        await Assert
            .That(Inspect(Edit(tree, model, candidate), assembly => Argument(assembly)(9)))
            .IsEqualTo(7);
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

    /// <summary>引数位置のオブジェクト生成が返す値の観測</summary>
    /// <param name="assembly">観測対象の生成物</param>
    /// <returns>初期化する値を引数に取る観測処理</returns>
    private static Func<int, int> Argument(Assembly assembly) =>
        assembly.GetType("Subject")!.GetMethod("Argument")!.CreateDelegate<Func<int, int>>();
}
