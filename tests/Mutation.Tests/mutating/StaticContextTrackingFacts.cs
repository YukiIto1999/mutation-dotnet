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
        "static readonly runtime::System.Text.RegularExpressions.Regex[] Field = { new(Read(1).ToString()) };"
    )]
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

    /// <summary>実行を伴わない定数の初期化子には元に無い型初期化子を足さず、static 初期化の外で走る本体も包まないこと</summary>
    /// <param name="declaration">定数で初期化する宣言か、static 初期化の間に走らない宣言</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("static int Field = 1;")]
    [Arguments("static string? Field = null;")]
    [Arguments("static bool Field { get; } = true;")]
    [Arguments("const int Field = 1 + 2;")]
    [Arguments("int Field = int.Parse(\"1\");")]
    [Arguments("Sample() { }")]
    [Arguments("static void Reset() { }")]
    [Arguments("[System.Obsolete] static void Reset() { }")]
    public async Task Constants_and_code_outside_static_initialization_are_left_alone(
        string declaration
    )
    {
        var (tree, model) = Snippet.Parse($"class Sample {{ {declaration} }}");
        var root = await tree.GetRootAsync();

        await Assert
            .That(ReferenceEquals(StaticContextRewriter.Rewrite(root, model), root))
            .IsTrue();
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
            Snippet.References.Select(reference =>
                reference.WithAliases(
                    reference.Display!.EndsWith("RegularExpressions.dll", StringComparison.Ordinal)
                        ? ["runtime"]
                        : ["global", "runtime"]
                )
            ),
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
