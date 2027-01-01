using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Tests;

/// <summary>書かれた文字列をコンパイラが別の引数の値にする引数を織り込みから除外するかの検査</summary>
public sealed class CapturedArgumentsFacts
{
    /// <summary>
    /// 織り込んだ assembly はどの変異も有効でないとき `CallerArgumentExpression` の引数に元と同じ文字列を渡すこと
    /// 文字列を渡す引数の中の変異だけを単体の source で判定しほかは織り込むこと
    /// </summary>
    /// <param name="call">呼び出しの式</param>
    /// <param name="captured">文字列を受け取る引数の中にある変異元の式(無ければ不在)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("Check(a > 1)", "a > 1")]
    [Arguments("Check(new[] { a }.Any(x => x is int i && i > 0))", "i > 0")]
    [Arguments("Check(((a > 1)))", "a > 1")]
    [Arguments("Check(value: a > 1)", "a > 1")]
    [Arguments("Check(((System.Func<bool>)(() => { return a > 1; }))())", "a > 1")]
    [Arguments("(a > 1).Must()", "a > 1")]
    [Arguments("Known.Must(a > 1)", "a > 1")]
    [Arguments("((bool?)(a > 1))?.Must()", "a > 1")]
    [Arguments("((bool?)(a > 1))?.Must().ToString()", "a > 1")]
    [Arguments("((int?)(a > 1 ? 1 : 2))?.Equals(Check(a == 2)).ToString()", "a == 2")]
    [Arguments("new Guard(a > 1).Text", "a > 1")]
    [Arguments("((Guard)new(a > 1)).Text", "a > 1")]
    [Arguments("new Derived(a).Text", null)]
    [Arguments("new Guard(true)[a > 1]", "a > 1")]
    [Arguments("new Guards { a > 1 }.Text", "a > 1")]
    [Arguments("Check(a > 1, \"given\")", null)]
    [Arguments("Pair(true, a > 1)", null)]
    [Arguments("a > 1 ? Check(a == 2) : Check(a != 2)", "a == 2")]
    public async Task The_text_of_a_captured_argument_is_the_written_one(
        string call,
        string? captured
    )
    {
        var source = SourceCalling(call);
        var (tree, model) = Snippet.Parse(source);
        var separate = new List<MutationCandidate>();
        var woven = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything,
            separate
        );
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var expected = Snippet.Inspect(
            model.Compilation,
            original => (string?)original.GetType("Sample")!.GetMethod("Run")!.Invoke(null, [2])
        );

        await Assert
            .That((string?)assembly.GetType("Sample")!.GetMethod("Run")!.Invoke(null, [2]))
            .IsEqualTo(expected);
        await Assert
            .That(separate.Any(candidate => candidate.Target.ToString() == captured))
            .IsEqualTo(captured is not null);
        await Assert
            .That(separate.Any(candidate => candidate.Target.ToString() == "b > 5"))
            .IsTrue();
        await Assert
            .That(woven.Any(candidate => candidate.Target.ToString() == "a > 1"))
            .IsEqualTo(captured != "a > 1" && call.Contains("a > 1", StringComparison.Ordinal));
        await Assert
            .That(
                separate.Where(candidate =>
                    candidate.Target.ToString() == captured
                    || candidate.Target.ToString() == "b > 5"
                )
            )
            .All(candidate =>
                CandidateCollector.SchemataExclusion(candidate, model) == "captured-argument"
            );
    }

    /// <summary>`CallerArgumentExpression` で文字列を受け取る引数を持つ型を揃えて Run の本体を呼び出しの式とした source</summary>
    /// <param name="call">Run の本体に置く呼び出しの式</param>
    /// <returns>検査する断片の C# ソース</returns>
    private static string SourceCalling(string call) =>
        $$"""
            using System.Linq;
            using System.Runtime.CompilerServices;
            public static class Known
            {
                public static string Must(this bool value, [CallerArgumentExpression("value")] string text = "") => text;
            }
            public class Guard
            {
                public Guard(bool value, [CallerArgumentExpression("value")] string text = "") { Text = text; }
                public string Text { get; }
                public string this[bool key, [CallerArgumentExpression("key")] string text = ""] => text;
            }
            public class Derived : Guard
            {
                public Derived(int b) : base(b > 5) { }
            }
            public class Guards : System.Collections.IEnumerable
            {
                public string Text { get; private set; } = "";
                public void Add(bool value, [CallerArgumentExpression("value")] string text = "") { Text = text; }
                public System.Collections.IEnumerator GetEnumerator() => throw new System.NotSupportedException();
            }
            public static class Sample
            {
                public static string Check(bool value, [CallerArgumentExpression("value")] string text = "") => text;
                public static string Pair(bool value, bool other, [CallerArgumentExpression("value")] string text = "") => text;
                public static string? Run(int a) => {{call}};
            }
            """;
}
