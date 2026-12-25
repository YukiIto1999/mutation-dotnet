using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;
using static Mutation.Tests.Snippet;

namespace Mutation.Tests;

/// <summary>型引数の推論に関わる collection 式の初期化子の除去の検査</summary>
public sealed partial class InitializerRemovalFacts
{
    /// <summary>型引数の推論に要素が要る collection 式を候補にせず、同じ file の残りの schemata が成立すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Collection_expressions_that_drive_type_inference_make_no_candidate()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Collections.Immutable;
            public static class Subject
            {
                private static readonly ImmutableDictionary<char, char> Wrappers = ImmutableDictionary.CreateRange([
                    new KeyValuePair<char, char>('(', ')'),
                    new KeyValuePair<char, char>('[', ']'),
                ]);
                private static readonly List<int> Field = [1, 2];
                private static List<T> Echo<T>(List<T> values) => values;
                private static int Count(List<int> values) => values.Count;
                public static int Observe() => Wrappers.Count * 1000 + Field.Count * 100 + Echo([3, 4]).Count * 10 + Count([5]);
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var sourceOnly = new List<MutationCandidate>();
        var candidates = Collect(tree, model, sourceOnly);
        await Assert.That(sourceOnly.Count).IsEqualTo(0);
        await Assert.That(candidates.Select(candidate => candidate.ReportTarget.ToString()).ToArray()).IsEquivalentTo(["[1, 2]", "[5]"]);

        var numbered = candidates.Select((candidate, id) => (id, candidate)).ToArray();
        var rewritten = SchemataRewriter.Rewrite(await tree.GetRootAsync(), numbered, new HashSet<int>());
        var compilation = model.Compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(MutantSwitchSource.Render(candidates.Count, "Subject")));
        var observed = Inspect(compilation, assembly =>
        {
            var activate = assembly.GetType("MutationInjected.MutantSwitch")!.GetMethod("Activate")!.CreateDelegate<Action<int, long>>();
            var observe = assembly.GetType("Subject")!.GetMethod("Observe")!.CreateDelegate<Func<int>>();
            activate(-1, long.MaxValue);
            var baseline = observe();
            activate(numbered.Single(pair => pair.candidate.ReportTarget.ToString() == "[5]").id, long.MaxValue);
            return (baseline, observe());
        });
        await Assert.That(observed).IsEqualTo((2221, 2220));
    }
}
