using Mutation.Infrastructure.Roslyn;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using TUnit.Core;

namespace Mutation.Tests;

/// <summary>static 初期化の実行時追跡の計装の検査</summary>
public sealed class StaticContextTrackingFacts
{
    /// <summary>static field 初期化子と static constructor への目印付け</summary>
    [Test]
    public async Task Static_initializers_and_constructors_are_annotated_on_load()
    {
        var (tree, _) = Snippet.Parse("class C { static int A = 1; int b = 2; static C() { } const int K = 3; }");
        var annotated = StaticContextRewriter.Annotate(await tree.GetRootAsync());
        var keys = annotated.GetAnnotatedNodes(StaticContextRewriter.AnnotationKind).ToArray();
        await Assert.That(keys.Length).IsEqualTo(2);
        await Assert.That(keys.OfType<EqualsValueClauseSyntax>().Count()).IsEqualTo(1);
        await Assert.That(keys.OfType<ConstructorDeclarationSyntax>().Count()).IsEqualTo(1);
    }

    /// <summary>包める初期化子だけへの型名の割り当て</summary>
    [Test]
    public async Task Only_wrappable_initializers_get_a_type()
    {
        var source = """
            class C
            {
                static int A = Compute();
                static int[] B = { 1, 2 };
                static string? N = null;
                static System.Collections.Generic.List<int> L = new();
                static int Compute() => 1;
            }
            """;
        var (tree, model) = Snippet.ParseAnnotated(source);
        var index = StaticInitializerIndex.Build(await tree.GetRootAsync(), model);
        var types = index.Values.Order().ToArray();
        await Assert.That(types.SequenceEqual(["global::System.Collections.Generic.List<int>", "int"])).IsTrue();
    }

    /// <summary>static 初期化中の probe は static hit にだけ記録され、通常の hit から分かれること</summary>
    [Test]
    public async Task Probes_hit_during_static_initialization_are_reported_as_static()
    {
        var source = """
            namespace Sample;

            public static class Seeded
            {
                public static readonly int Seed = Compute(4);

                public static int Plain(int a) => a + 1;

                private static int Compute(int basis) => basis * 2;
            }
            """;
        var (assembly, mutantCount) = Snippet.EmitWithSchemata(source, trackStatic: true);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        control.GetMethod("StartCoverage")!.Invoke(null, []);
        var seeded = assembly.GetType("Sample.Seeded")!;
        _ = seeded.GetField("Seed")!.GetValue(null);
        seeded.GetMethod("Plain")!.Invoke(null, [1]);
        var hits = (int[])control.GetMethod("DrainHits")!.Invoke(null, [])!;
        var staticHits = (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!;
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
        await Assert.That(mutantCount).IsEqualTo(2);
        await Assert.That(hits.Length).IsEqualTo(1);
        await Assert.That(staticHits.Length).IsEqualTo(1);
    }

    /// <summary>static 初期化子の計装は値を delegate に移さず、初期化中の reflection が見る呼び出し元を元の初期化のまま保つこと</summary>
    [Test]
    public async Task Tracked_initializers_keep_their_containing_method()
    {
        var source = """
            namespace Sample;

            public static class Origin
            {
                public static readonly string Initializer = Name(System.Reflection.MethodBase.GetCurrentMethod()!.Name, 2 + 3);

                private static string Name(string method, int seed) => method;
            }
            """;
        var (assembly, _) = Snippet.EmitWithSchemata(source, trackStatic: true);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        control.GetMethod("StartCoverage")!.Invoke(null, []);
        var initializer = assembly.GetType("Sample.Origin")!.GetField("Initializer")!.GetValue(null);
        var staticHits = (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!;
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
        await Assert.That(initializer).IsEqualTo(".cctor");
        await Assert.That(staticHits).IsNotEmpty();
    }

    /// <summary>同じ関数を初期化中と通常の呼び出しで通ったときの被覆を区別すること</summary>
    [Test]
    public async Task Expression_bodied_constructor_records_the_same_site_as_both_static_and_regular()
    {
        const string source = """
            public static class Sample
            {
                static Sample() => Saved = Read();
                public static readonly bool Saved;
                public static bool Read() => MutationInjected.MutantSwitch.IsActive(0);
            }
            """;
        var (tree, model) = Snippet.ParseAnnotated(source);
        var root = await tree.GetRootAsync();
        var rewritten = StaticContextRewriter.Rewrite(root, StaticInitializerIndex.Build(root, model), new HashSet<string>());
        var compilation = model.Compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(MutantSwitchSource.Render(1, "Sample")));
        var (direct, duringInitialization) = Snippet.Inspect(compilation, assembly =>
        {
            var control = assembly.GetType("MutationInjected.MutantSwitch")!;
            control.GetMethod("StartCoverage")!.Invoke(null, []);
            assembly.GetType("Sample")!.GetMethod("Read")!.Invoke(null, []);
            return ((int[])control.GetMethod("DrainHits")!.Invoke(null, [])!,
                    (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!);
        });
        await Assert.That(direct).IsEquivalentTo([0]);
        await Assert.That(duringInitialization).IsEquivalentTo([0]);
    }

    /// <summary>module initializer の中で通る変異を、本体の形によらず static の被覆として記録し、終わった後の呼び出しと分けること</summary>
    /// <param name="body">module initializer の本体</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("{ Saved = Read(4); }")]
    [Arguments("=> Saved = Read(4);")]
    public async Task Module_initializers_record_their_probes_as_static(string body)
    {
        var (assembly, _) = Snippet.EmitWithSchemata($$"""
            public static class Boot
            {
                private static int Saved;
                [System.Runtime.CompilerServices.ModuleInitializer]
                public static void Init() {{body}}
                public static int Read(int seed) => seed * 2;
            }
            """, trackStatic: true);
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        var boot = assembly.GetType("Boot")!;
        control.GetMethod("StartCoverage")!.Invoke(null, []);
        boot.GetMethod("Init")!.Invoke(null, []);
        var during = ((int[])control.GetMethod("DrainHits")!.Invoke(null, [])!, (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!);
        boot.GetMethod("Read")!.Invoke(null, [1]);
        var after = ((int[])control.GetMethod("DrainHits")!.Invoke(null, [])!, (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!);
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);

        await Assert.That(during.Item1).IsEmpty();
        await Assert.That(during.Item2).IsNotEmpty();
        await Assert.That(after.Item1).IsNotEmpty();
        await Assert.That(after.Item2).IsEmpty();
    }
}
