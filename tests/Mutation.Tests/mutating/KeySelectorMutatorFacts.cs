using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Composition;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;
using static Mutation.Tests.KeySelectorCandidates;

namespace Mutation.Tests;

/// <summary>KeyValuePair のキー選択で値のメンバーとキーを取り違える変異の候補と単体編集の検査</summary>
public sealed class KeySelectorMutatorFacts
{
    /// <summary>格納用のキーではなく値のメンバー名で大文字小文字を無視して引く索引</summary>
    private const string Lookup = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Linq;
        public sealed record Member(string Name);
        public static class Members
        {
            public static string Observe()
            {
                var members = new Dictionary<string, Member> { ["key"] = new("Name") };
                var byName = members.ToLookup(x => x.Value.Name, x => x, StringComparer.OrdinalIgnoreCase);
                return string.Join(",", byName["name"].Select(x => x.Key));
            }
        }
        """;

    /// <summary>値のメンバー名で引くテストを失敗させる一件の正確なソース編集</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_the_key_selector_is_rewritten_to_the_stored_key()
    {
        var (tree, model) = Snippet.Parse(Lookup);
        var candidate = Candidates(tree, model).Single();
        await Assert.That(candidate.ReplacementText).IsEqualTo("x.Key");
        var edit = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        await Assert.That(edit.Text).IsEqualTo("Key");
        var patched = Lookup[..edit.Start] + edit.Text + Lookup[edit.End..];
        await Assert
            .That(patched)
            .IsEqualTo(
                Lookup.Replace(
                    "ToLookup(x => x.Value.Name, x => x,",
                    "ToLookup(x => x.Key, x => x,",
                    StringComparison.Ordinal
                )
            );
        await Assert.That(Snippet.Inspect(model.Compilation, Observe)).IsEqualTo("key");
        await Assert
            .That(Snippet.Inspect(Snippet.Parse(patched).Model.Compilation, Observe))
            .IsEqualTo("");
    }

    /// <summary>schemata に織り込んだ置換の活性化時だけの取り違え</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Schemata_switches_the_selector_only_when_active()
    {
        var (tree, model) = Snippet.Parse(Lookup);
        var root = await tree.GetRootAsync();
        var candidates = CandidateCollector.Collect(
            root,
            model,
            CandidateCollector.OperatorsFor([nameof(KeySelectorMutator)]),
            MutationPolicy.Everything
        );
        await Assert.That(candidates.Count).IsEqualTo(1);
        var rewritten = SchemataRewriter.Rewrite(
            root,
            candidates.Select((candidate, index) => (index, candidate)).ToArray(),
            new HashSet<int>()
        );
        var compilation = model
            .Compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options))
            .AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(MutantSwitchSource.Render(candidates.Count, "Subject"))
            );
        var values = Snippet.Inspect(
            compilation,
            assembly =>
            {
                var activate = assembly
                    .GetType("MutationInjected.MutantSwitch")!
                    .GetMethod("Activate")!
                    .CreateDelegate<Action<int, long>>();
                return Enumerable
                    .Range(-1, 2)
                    .Select(id =>
                    {
                        activate(id, long.MaxValue);
                        return Observe(assembly);
                    })
                    .ToArray();
            }
        );
        await Assert.That(values.SequenceEqual(["key", ""])).IsTrue();
    }

    /// <summary>明示した場合だけ選ばれる登録</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Key_swaps_require_an_explicit_registered_operator_name()
    {
        await Assert
            .That(CandidateCollector.OperatorsFor(null).Any(op => op is KeySelectorMutator))
            .IsFalse();
        await Assert
            .That(
                CandidateCollector.OperatorsFor(["keyselectormutator"]).Single()
                    is KeySelectorMutator
            )
            .IsTrue();
        await Assert.That(BuildCore.OperatorSelectionError(["keyselectormutator"])).IsNull();
    }

    /// <summary>元のソースか変異後のソースの生成物から観測する索引の結果</summary>
    /// <param name="assembly">断片の生成物</param>
    /// <returns>メンバー名で引いた要素のキーの連結</returns>
    private static string Observe(Assembly assembly) =>
        assembly.GetType("Members")!.GetMethod("Observe")!.CreateDelegate<Func<string>>()();
}
