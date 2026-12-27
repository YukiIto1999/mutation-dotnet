using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>無視を指定した演算子と method の変異を、受信側の変異を残して除く選別の検査</summary>
public sealed class MutationPolicyIgnoredFacts
{
    /// <summary>演算子除外が大文字小文字を区別しないこと</summary>
    [Test]
    public async Task Ignored_operators_drop_their_candidates()
    {
        var policy = new MutationPolicy(
            MutationScope.FromPatterns([]),
            changedFiles: null,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "literalmutator" },
            new HashSet<string>(StringComparer.Ordinal)
        );
        var candidates = Snippet.Collect(
            """class C { string M(bool f) => f ? "a" : "b"; }""",
            policy
        );
        await Assert.That(candidates.Any(c => c.OperatorName == "LiteralMutator")).IsFalse();
        await Assert.That(candidates.Any(c => c.OperatorName == "ConditionMutator")).IsTrue();
    }

    /// <summary>無視した method の呼び出しとその引数の変異だけが消え、受信側の変異が残ること</summary>
    /// <param name="statement">無視する <c>Skip</c> の呼び出しを含む文</param>
    /// <param name="kept">残る変異の、変異前のコード</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("Skip(a + b);", new string[0])]
    [Arguments("Skip(Keep(a + b));", new string[0])]
    [Arguments("log?.Skip(a + b);", new string[0])]
    [Arguments("log?.Next?.Skip(a + b);", new string[0])]
    [Arguments("log.Of(a + b).Skip(a - b);", new[] { "a + b" })]
    [Arguments("Keep(a + b);", new[] { "Keep(a + b);", "a + b" })]
    [Arguments("await SkipAsync(a + b);", new string[0])]
    [Arguments(
        "await SkipAsync(a + b).WaitAsync(default(System.Threading.CancellationToken));",
        new string[0]
    )]
    [Arguments(
        "await KeepAsync(a + b).WaitAsync(default(System.Threading.CancellationToken));",
        new[]
        {
            "await KeepAsync(a + b).WaitAsync(default(System.Threading.CancellationToken));",
            "a + b",
        }
    )]
    [Arguments("if (Keep(a - b).Equals(1)) return;", new[] { "Keep(a - b).Equals(1)", "a - b" })]
    [Arguments("if (Skip(a - b)) return;", new string[0])]
    [Arguments(
        "if (await KeepAsync(a - b).WaitAsync(default(System.Threading.CancellationToken))) return;",
        new[]
        {
            "await KeepAsync(a - b).WaitAsync(default(System.Threading.CancellationToken))",
            "a - b",
        }
    )]
    [Arguments("if (await SkipAsync(a - b)) return;", new string[0])]
    public async Task Ignored_methods_drop_their_calls_and_arguments_but_not_their_receivers(
        string statement,
        string[] kept
    )
    {
        var source = $$"""
            using System.Threading.Tasks;
            class Log
            {
                public Log? Next;
                public Log Of(int v) => this;
                public void Skip(int v) { }
            }
            class C
            {
                static int Keep(int v) => v;
                static Task<bool> KeepAsync(int v) => null!;
                static bool Skip(int v) => true;
                static Task<bool> SkipAsync(int v) => null!;
                static async Task M(Log log, int a, int b)
                {
                    {{statement}}
                }
            }
            """;
        var all = Within(source, statement, new HashSet<string>(StringComparer.Ordinal));
        var ignored = Within(
            source,
            statement,
            new HashSet<string>(StringComparer.Ordinal) { "Skip", "SkipAsync", "WaitAsync" }
        );

        await Assert.That(all).IsNotEmpty();
        await Assert.That(ignored).IsEquivalentTo(kept);
    }

    /// <summary>無視した method の入れ替えが、条件付き access の中でも受信側の変異を残して消えること</summary>
    /// <param name="expression">LINQ の呼び出しの連なり</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("xs.OrderBy(x => x).First(x => x > 1)")]
    [Arguments("xs?.OrderBy(x => x).First(x => x > 1)")]
    public async Task Ignored_methods_drop_their_name_swaps(string expression)
    {
        var source = $$"""
            using System.Linq;
            class C { int? M(int[] xs) => {{expression}}; }
            """;

        var all = Snippet.Collect(source, Ignoring(new HashSet<string>(StringComparer.Ordinal)));
        var ignored = Snippet.Collect(
            source,
            Ignoring(new HashSet<string>(StringComparer.Ordinal) { "First" })
        );

        await Assert
            .That(
                all.Count(candidate =>
                    candidate.OperatorName == "LinqMethodMutator"
                    && candidate.ReplacementText.Contains("Last", StringComparison.Ordinal)
                )
            )
            .IsEqualTo(1);
        await Assert
            .That(
                ignored
                    .Where(candidate => candidate.OperatorName == "LinqMethodMutator")
                    .Select(candidate => candidate.ReplacementText)
                    .Single()
            )
            .Contains("OrderByDescending");
        await Assert
            .That(ignored.Any(candidate => candidate.ReportTarget.ToString() == "x > 1"))
            .IsFalse();
    }

    /// <summary>指定した文の中を報告範囲とする変異の、重複を除いた変異前のコード</summary>
    private static string[] Within(string source, string statement, IReadOnlySet<string> methods)
    {
        var start = source.IndexOf(statement, StringComparison.Ordinal);
        return
        [
            .. Snippet
                .Collect(source, Ignoring(methods))
                .Where(candidate =>
                    candidate.ReportTarget.SpanStart >= start
                    && candidate.ReportTarget.Span.End <= start + statement.Length
                )
                .Select(candidate => candidate.ReportTarget.ToString())
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>指定した名前の method だけを変異させない方針</summary>
    private static MutationPolicy Ignoring(IReadOnlySet<string> methods) =>
        new(
            MutationScope.FromPatterns([]),
            changedFiles: null,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            methods
        );
}
