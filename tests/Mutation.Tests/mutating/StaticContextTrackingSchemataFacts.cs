using TUnit.Core;

namespace Mutation.Tests;

/// <summary>
/// schemata に織り込んだ static 追跡の probe の記録に関する検査
/// 初期化の意味が保たれるかの検査
/// </summary>
public sealed class StaticContextTrackingSchemataFacts
{
    /// <summary>static 初期化中の probe は static hit にだけ記録されて通常の hit から分かれること</summary>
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

    /// <summary>static 初期化子の計装は値を delegate に移さず初期化中の reflection が見る呼び出し元を元の初期化のまま保つこと</summary>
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

    /// <summary>module initializer の中で通る変異を本体の形によらず static の被覆として記録して終わった後の呼び出しと分けること</summary>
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

    /// <summary>別名の型で宣言した空の配列は計装の後も宣言ごとに別の object であること</summary>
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
}
