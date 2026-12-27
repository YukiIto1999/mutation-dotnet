using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>LINQ の入れ替え先と束縛による候補の制限の検査</summary>
public sealed class LinqMethodMutatorFacts
{
    /// <summary>同じ型から同じ戻り値の型に解決する LINQ の入れ替え</summary>
    [Test]
    public async Task Missing_linq_swaps_have_exact_replacements()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            class C
            {
                int A(IEnumerable<int> a) => a.First();
                int B(IEnumerable<int> b) => b.FirstOrDefault();
                int C1(IEnumerable<int> c) => c.Single();
                int D(IEnumerable<int> d) => d.SingleOrDefault();
                int E(IEnumerable<int> e) => e.Sum();
                int F(IQueryable<int> f) => f.Count();
                double G(IEnumerable<double> g) => g.Average();
                IEnumerable<int> H(IEnumerable<int> h) => h.Reverse();
                IEnumerable<int> I(IEnumerable<int> i) => i.AsEnumerable();
                int J(IEnumerable<int> j) => j.MinBy(x => x);
                int K(IEnumerable<int> k) => k.MaxBy(x => x);
                IEnumerable<int> L(IEnumerable<int> l) => l.Order();
                IEnumerable<int> M(IEnumerable<int> m) => m.OrderDescending();
                IEnumerable<int> N(IEnumerable<int> n, int[] xs) => n.UnionBy(xs, x => x);
                IEnumerable<int> O(IEnumerable<int> o, int[] xs) => o.IntersectBy(xs, x => x);
                IEnumerable<int> P(IEnumerable<int> p) => p.Append(0);
                IEnumerable<int> Q(IEnumerable<int> q) => q.Prepend(0);
                int R(IQueryable<int> r) => Queryable.Single<int>(r);
            }
            """;
        var candidates = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "LinqMethodMutator")
            .ToArray();

        await Assert
            .That(candidates.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo([
                "a.Last()",
                "a.FirstOrDefault()",
                "b.LastOrDefault()",
                "b.First()",
                "c.SingleOrDefault()",
                "d.Single()",
                "e.Max()",
                "f.Sum()",
                "g.Min()",
                "h.AsEnumerable()",
                "i.Reverse()",
                "j.MaxBy(x => x)",
                "k.MinBy(x => x)",
                "l.OrderDescending()",
                "m.Order()",
                "n.IntersectBy(xs, x => x)",
                "o.UnionBy(xs, x => x)",
                "p.Prepend(0)",
                "q.Append(0)",
                "Queryable.SingleOrDefault<int>(r)",
            ]);
        await Assert.That(candidates.All(CandidatePatch.ReparsesIdentically)).IsTrue();
    }

    /// <summary>既定値を受けない多重定義や別の型へ解決する置換の抑止</summary>
    [Test]
    public async Task Missing_overloads_foreign_methods_and_changed_result_types_are_excluded()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            static class Shadow
            {
                public static int Last(this int[] a) => a.Length;
            }
            class C
            {
                int A(int[] a) => a.First();
                int B(int[] b) => b.SingleOrDefault(defaultValue: 42);
                int C1(long[] c) => c.Count();
                double D(int[] d) => d.Average();
                IEnumerable<int> E(List<int> e) => e.AsEnumerable();
                IQueryable<int> F(IQueryable<int> f) => f.Reverse();
                bool G(int[] g) => Enumerable.Any(g);
                int H(int[] h) => h.Count(i => i > 0);
                int? I(int[]? i) => i?.First();
                int? J(Fake? j) => j?.Single();
                int? K(int[]? k) => k?.SingleOrDefault(defaultValue: 42);
                int? L(long[]? l) => l?.Count();
                int M(Fake m) => m.Single();
            }
            class Fake
            {
                public int Single() => 1;
                public int SingleOrDefault() => 0;
            }
            """;
        var replacements = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "LinqMethodMutator")
            .Select(c => c.ReplacementText)
            .ToArray();

        await Assert.That(replacements).IsEquivalentTo(["a.FirstOrDefault()", "FirstOrDefault"]);
    }

    /// <summary>条件付きアクセスの連鎖内で選んだ呼び出しだけの単体編集</summary>
    [Test]
    public async Task Chained_calls_bind_in_place_and_report_only_the_edited_name()
    {
        const string source = """
            using System.Linq;
            class C<T> where T : class
            {
                public IQueryable<T>? Rows { get; set; }
                public T? Read(C<T>? c) => c?.Rows?.Skip(1).First<T>();
                static readonly int[]? items;
                static readonly int? Item = items?.Single();
            }
            """;
        var swaps = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "LinqMethodMutator")
            .ToArray();
        await Assert
            .That(swaps.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["Take", "Last<T>", "FirstOrDefault<T>", "SingleOrDefault"]);
        foreach (var swap in swaps)
        {
            var edit = ((SourceRendering.Rendered)SourceEdits.Render(swap)).Patch;
            var site = swap.ReportTarget.Span;
            await Assert
                .That(source[..edit.Start] + edit.Text + source[edit.End..])
                .IsEqualTo(source[..site.Start] + swap.ReplacementText + source[site.End..]);
        }

        var policy = new MutationPolicy(
            MutationScope.FromPatterns([]),
            null,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.Ordinal) { "First" }
        );
        var allowed = Snippet
            .Collect(source, policy)
            .Where(c => c.OperatorName == "LinqMethodMutator");
        await Assert
            .That(allowed.Select(c => c.ReplacementText).ToArray())
            .IsEquivalentTo(["Take", "SingleOrDefault"]);
    }

    /// <summary>活性化した変異でも受信側を一度だけ評価する条件付きアクセスの短絡</summary>
    [Test]
    public async Task Schemata_preserve_both_null_checks_and_evaluate_arguments_only_for_nonnull_receivers()
    {
        const string source = """
            using System;
            using System.Linq;
            public static class Query
            {
                public static int? Read(Func<int[]?[]?> receiver, Func<Func<int, bool>> predicate)
                    => receiver()?[0]?.First<int>(predicate());
            }
            """;
        var candidates = Snippet.Collect(source);
        var (assembly, _) = Snippet.EmitWithSchemata(source);
        var read = assembly
            .GetType("Query")!
            .GetMethod("Read")!
            .CreateDelegate<Func<Func<int[]?[]?>, Func<Func<int, bool>>, int?>>();
        var activate = assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .CreateDelegate<Action<int, long>>();
        foreach (
            var (name, nonempty, throws) in new[]
            {
                ("", 2, true),
                ("Last<int>", 9, true),
                ("FirstOrDefault<int>", 2, false),
            }
        )
        {
            var id =
                name.Length == 0
                    ? -1
                    : candidates
                        .Select((c, i) => (c, i))
                        .Single(p =>
                            p.c.OperatorName == "LinqMethodMutator" && p.c.ReplacementText == name
                        )
                        .i;
            activate(id, long.MaxValue);
            await Assert.That(Observe(null)).IsEqualTo(((int?)null, false, 1, 0));
            await Assert.That(Observe([null])).IsEqualTo(((int?)null, false, 1, 0));
            await Assert
                .That(
                    Observe([
                        [2, 9],
                    ])
                )
                .IsEqualTo(((int?)nonempty, false, 1, 1));
            await Assert
                .That(
                    Observe([
                        [],
                    ])
                )
                .IsEqualTo((throws ? (int?)null : 0, throws, 1, 1));
        }

        (int? Value, bool Threw, int Receivers, int Arguments) Observe(int[]?[]? items)
        {
            int receivers = 0,
                arguments = 0;
            try
            {
                var value = read(
                    () =>
                    {
                        receivers++;
                        return items;
                    },
                    () =>
                    {
                        arguments++;
                        return _ => true;
                    }
                );
                return (value, false, receivers, arguments);
            }
            catch (InvalidOperationException)
            {
                return (null, true, receivers, arguments);
            }
        }
    }
}
