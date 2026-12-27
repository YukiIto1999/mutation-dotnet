using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>static 初期化の実行時追跡の計装の検査</summary>
public sealed class StaticContextTrackingFacts
{
    /// <summary>
    /// 宣言の形と型の書き方によらず、static 初期化の中の到達を static の被覆として記録し、初期化の後の到達と分けること。
    /// 漏れた形は、最初に型へ触れたテストだけの到達として記録される
    /// </summary>
    /// <param name="declaration">Field を初期化する宣言</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("static readonly int Field = Read(1);")]
    [Arguments("static readonly int First = 1, Field = Read(1);")]
    [Arguments("static int Field { get; } = Read(1);")]
    [Arguments("static readonly int[] Field = { Read(1), 2 };")]
    [Arguments("static readonly int[]? Field = { Read(1) };")]
    [Arguments("static readonly int[,] Field = { { Read(1) }, { 2 } };")]
    [Arguments("static readonly int[][] Field = { new[] { Read(1) }, new int[2] };")]
    [Arguments("static readonly Numbers Field = { Read(1), 2 };")]
    [Arguments("static readonly Numbers? Field = { Read(1) };")]
    [Arguments("static readonly Grid Field = { { Read(1) }, { 2 } };")]
    [Arguments("static readonly System.Collections.Generic.List<int> Field = new() { Read(1) };")]
    [Arguments(
        "static readonly System.Collections.Immutable.ImmutableArray<int> Field = [Read(1)];"
    )]
    [Arguments("static readonly (int First, string? Second) Field = (Read(1), null);")]
    [Arguments("static readonly long? Field = Read(1);")]
    [Arguments("static readonly dynamic Field = Read(1);")]
    [Arguments("static readonly int Field = (int)((dynamic)Read(1)).CompareTo(1);")]
    [Arguments("static readonly int Field = Sum(stackalloc int[] { Read(1), 2 });")]
    [Arguments("static readonly Wrapped Field = 1;")]
    [Arguments("static readonly runtime::System.Version Field = new(Read(1), 0);")]
    [Arguments(
        "static readonly System.Func<int, int> Field = Read(1) == 1 ? Read : throw new System.InvalidOperationException();"
    )]
    [Arguments("static event System.Func<int, int> Field = Bind(Read(1));")]
    [Arguments("static unsafe int* Field = (int*)Read(1);")]
    [Arguments("static unsafe void* Field = Read(1) == 0 ? (void*)1 : null;")]
    [Arguments("static unsafe delegate*<int, int> Field = Read(1) == 1 ? &Read : null;")]
    [Arguments("static readonly unsafe int*[] Field = { (int*)Read(1) };")]
    [Arguments("static readonly int Field; static Sample() { Field = Read(1); }")]
    [Arguments("static readonly int Field; static Sample() => Field = Read(1);")]
    [Arguments(
        "static readonly int Field; static Sample() => throw new System.InvalidOperationException(Read(1).ToString());"
    )]
    public async Task Every_form_of_static_initialization_is_tracked(string declaration)
    {
        var observed = Observe(
            $$"""
            extern alias runtime;
            using Numbers = int[];
            using Grid = int[,];
            using static Reader;
            #nullable enable
            public static class Reader
            {
                public static int Read(int seed) => MutationInjected.MutantSwitch.IsActive(0) ? 0 : seed;
            }
            public readonly struct Wrapped
            {
                public static implicit operator Wrapped(int seed) { Read(seed); return default; }
            }
            public class Sample
            {
                public {{declaration}}
                private static int Sum(System.ReadOnlySpan<int> values) => values.Length;
                private static System.Func<int, int> Bind(int seed) => _ => seed;
            }
            """
        );

        await Assert.That(observed.During).IsEqualTo((0, 1));
        await Assert.That(observed.After).IsEqualTo((1, 0));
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
        var initializer = assembly
            .GetType("Sample.Origin")!
            .GetField("Initializer")!
            .GetValue(null);
        var staticHits = (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!;
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);
        await Assert.That(initializer).IsEqualTo(".cctor");
        await Assert.That(staticHits).IsNotEmpty();
    }

    /// <summary>module initializer の中で通る変異を、本体の形によらず static の被覆として記録し、終わった後の呼び出しと分けること</summary>
    /// <param name="body">module initializer の本体</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("{ Saved = Read(4); }")]
    [Arguments("=> Saved = Read(4);")]
    public async Task Module_initializers_record_their_probes_as_static(string body)
    {
        var (assembly, _) = Snippet.EmitWithSchemata(
            $$"""
            public static class Boot
            {
                private static int Saved;
                [System.Runtime.CompilerServices.ModuleInitializer]
                public static void Init() {{body}}
                public static int Read(int seed) => seed * 2;
            }
            """,
            trackStatic: true
        );
        var control = assembly.GetType("MutationInjected.MutantSwitch")!;
        var boot = assembly.GetType("Boot")!;
        control.GetMethod("StartCoverage")!.Invoke(null, []);
        boot.GetMethod("Init")!.Invoke(null, []);
        var during = (
            (int[])control.GetMethod("DrainHits")!.Invoke(null, [])!,
            (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!
        );
        boot.GetMethod("Read")!.Invoke(null, [1]);
        var after = (
            (int[])control.GetMethod("DrainHits")!.Invoke(null, [])!,
            (int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!
        );
        control.GetMethod("Activate")!.Invoke(null, [-1, long.MaxValue]);

        await Assert.That(during.Item1).IsEmpty();
        await Assert.That(during.Item2).IsNotEmpty();
        await Assert.That(after.Item1).IsNotEmpty();
        await Assert.That(after.Item2).IsEmpty();
    }

    /// <summary>実行を伴わない定数の初期化子には、元に無い型初期化子を足さないこと</summary>
    /// <param name="declaration">定数で初期化する宣言</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("static int Field = 1;")]
    [Arguments("static string? Field = null;")]
    [Arguments("static bool Field { get; } = true;")]
    [Arguments("const int Field = 1 + 2;")]
    [Arguments("int Field = int.Parse(\"1\");")]
    public async Task Constant_and_instance_initializers_are_left_alone(string declaration)
    {
        var (tree, model) = Snippet.Parse($"class Sample {{ {declaration} }}");
        var root = await tree.GetRootAsync();

        await Assert
            .That(ReferenceEquals(StaticContextRewriter.Rewrite(root, model), root))
            .IsTrue();
    }

    /// <summary>別名の型で宣言した空の配列は、計装の後も宣言ごとに別の object であること</summary>
    [Test]
    public async Task Empty_arrays_of_an_aliased_type_stay_separate_objects()
    {
        var (assembly, _) = Snippet.EmitWithSchemata(
            """
            using Numbers = int[];
            public static class Pair { public static readonly Numbers First = {}, Second = {}; }
            """,
            trackStatic: true
        );
        object? Value(string name) => assembly.GetType("Pair")!.GetField(name)!.GetValue(null);

        await Assert.That(ReferenceEquals(Value("First"), Value("Second"))).IsFalse();
    }

    /// <summary>計装した Sample の初期化の間と、その後の Reader.Read の呼び出しの、通常と static の到達の数</summary>
    private static ((int Regular, int Static) During, (int Regular, int Static) After) Observe(
        string source
    )
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var switches = CSharpSyntaxTree.ParseText(MutantSwitchSource.Render(1, "Sample"));
        var original = CSharpCompilation.Create(
            $"Tracked{Guid.NewGuid():N}",
            [tree, switches],
            Snippet.References.Select(reference => reference.WithAliases(["global", "runtime"])),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)
        );
        var compilation = original.ReplaceSyntaxTree(
            tree,
            tree.WithRootAndOptions(
                StaticContextRewriter.Rewrite(tree.GetRoot(), original.GetSemanticModel(tree)),
                tree.Options
            )
        );
        return Snippet.Inspect(
            compilation,
            assembly =>
            {
                var control = assembly.GetType("MutationInjected.MutantSwitch")!;
                (int, int) Drained() =>
                    (
                        ((int[])control.GetMethod("DrainHits")!.Invoke(null, [])!).Length,
                        ((int[])control.GetMethod("DrainStaticHits")!.Invoke(null, [])!).Length
                    );
                control.GetMethod("StartCoverage")!.Invoke(null, []);
                try
                {
                    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                        assembly.GetType("Sample")!.TypeHandle
                    );
                }
                catch (TypeInitializationException)
                {
                    // 初期化が例外で終わる形も、到達の記録だけを見る
                }

                var during = Drained();
                assembly.GetType("Reader")!.GetMethod("Read")!.Invoke(null, [1]);
                return (during, Drained());
            }
        );
    }
}
