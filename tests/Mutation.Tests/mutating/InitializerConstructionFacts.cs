using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using static Mutation.Tests.Snippet;

namespace Mutation.Tests;

/// <summary>構築引数とコンストラクターの評価を保つオブジェクト初期化子の除去の検査</summary>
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

    /// <summary>引数位置のオブジェクト生成が返す値の観測</summary>
    /// <param name="assembly">観測対象の生成物</param>
    /// <returns>初期化する値を引数に取る観測処理</returns>
    private static Func<int, int> Argument(Assembly assembly) =>
        assembly.GetType("Subject")!.GetMethod("Argument")!.CreateDelegate<Func<int, int>>();
}
