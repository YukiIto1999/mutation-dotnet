using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>条件付きアクセスの連鎖の中で LINQ を入れ替える単体編集と schemata での受信側と引数の評価の検査</summary>
public sealed class LinqMethodMutatorConditionalAccessFacts
{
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
            activate(SwitchIdOf(candidates, name), long.MaxValue);
            await Assert.That(Observe(read, null)).IsEqualTo(((int?)null, false, 1, 0));
            await Assert.That(Observe(read, [null])).IsEqualTo(((int?)null, false, 1, 0));
            await Assert
                .That(
                    Observe(
                        read,
                        [
                            [2, 9],
                        ]
                    )
                )
                .IsEqualTo(((int?)nonempty, false, 1, 1));
            await Assert
                .That(
                    Observe(
                        read,
                        [
                            [],
                        ]
                    )
                )
                .IsEqualTo((throws ? (int?)null : 0, throws, 1, 1));
        }
    }

    /// <summary>名前への LINQ の入れ替えを活性化する変異の番号(空の名前なら元の動作の -1)</summary>
    /// <param name="candidates">断片から集めた変異候補の列</param>
    /// <param name="name">入れ替え先の表示(空なら変異なし)</param>
    /// <returns>MutantSwitch に渡す変異の番号</returns>
    private static int SwitchIdOf(IReadOnlyList<MutationCandidate> candidates, string name) =>
        name.Length == 0
            ? -1
            : candidates
                .Select((c, i) => (c, i))
                .Single(p => p.c.OperatorName == "LinqMethodMutator" && p.c.ReplacementText == name)
                .i;

    /// <summary>一回の読み取りの結果・例外の有無・受信側と引数を評価した回数</summary>
    /// <param name="read">schemata 込みで生成した Query.Read</param>
    /// <param name="items">受信側が返す配列の配列</param>
    /// <returns>読み取った値・InvalidOperationException の有無・受信側と引数の評価回数</returns>
    private static (int? Value, bool Threw, int Receivers, int Arguments) Observe(
        Func<Func<int[]?[]?>, Func<Func<int, bool>>, int?> read,
        int[]?[]? items
    )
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
