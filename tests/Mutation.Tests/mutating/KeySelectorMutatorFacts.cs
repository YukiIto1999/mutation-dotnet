using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Composition;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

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

    /// <summary>対象の各 Enumerable メソッドの keySelector に対する同じ置換</summary>
    /// <param name="call">Value のメンバーを一度だけキーに選ぶ呼び出し</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("members.ToDictionary(x => x.Value.Name)")]
    [Arguments("members.GroupBy(x => x.Value.Name, x => x.Key)")]
    [Arguments("members.OrderBy(static x => x.Value.Code)")]
    [Arguments(
        "members.OrderByDescending(keySelector: (KeyValuePair<string, Member> x) => x.Value.Name)"
    )]
    [Arguments("members.OrderBy(x => x.Key).ThenBy(x => x.Value.Name)")]
    [Arguments(
        "members.OrderBy(x => x.Key).ThenByDescending(x => x.Value.Name /* kept */, StringComparer.Ordinal)"
    )]
    public async Task Every_supported_key_selector_swaps_to_the_key(string call)
    {
        var source = Harness(call);
        var (tree, model) = Snippet.Parse(source);
        await Assert.That(Errors(model)).IsEmpty();
        var candidate = Candidates(tree, model).Single();
        var edit = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var member = call.Contains("x.Value.Code", StringComparison.Ordinal)
            ? "x.Value.Code"
            : "x.Value.Name";
        await Assert
            .That(source[..edit.Start] + edit.Text + source[edit.End..])
            .IsEqualTo(source.Replace(member, "x.Key", StringComparison.Ordinal));
    }

    /// <summary>配列が基底型から継承した Length と整数のキーの取り違え</summary>
    [Test]
    public async Task Array_length_can_be_mistaken_for_an_integer_key()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            class C { object Sort(Dictionary<int, string[]> items) => items.OrderBy(x => x.Value.Length); }
            """;
        var (tree, model) = Snippet.Parse(source);
        var candidate = Candidates(tree, model).Single();
        await Assert
            .That(CandidatePatch.Source(candidate))
            .IsEqualTo(source.Replace("x.Value.Length", "x.Key", StringComparison.Ordinal));
    }

    /// <summary>キー選択に似ていても同じ型の Value のメンバーを直接返さない呼び出しの排除</summary>
    /// <param name="call">対象外の呼び出し</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("members.ToLookup(x => x.Key, x => x.Value.Name)")]
    [Arguments("members.ToLookup(x => x.Value.Name, 0)")]
    [Arguments("members.MaxBy(x => x.Value.Name)")]
    [Arguments("members.AsQueryable().OrderBy(x => x.Value.Name)")]
    [Arguments("pairs.OrderBy(x => x.Value.Name)")]
    [Arguments("members.ToLookup(x => x.Value.Order)")]
    [Arguments("members.ToLookup(x => x.Value.Alias)")]
    [Arguments("members.ToLookup(x => x.Value.Reference)")]
    [Arguments("nullableKeys.ToLookup(x => x.Value.Name)")]
    [Arguments("dynamics.ToLookup(x => x.Value.Name)")]
    [Arguments("members.ToLookup<KeyValuePair<string, Member>, object>(x => x.Value.Name)")]
    [Arguments("members.ToLookup<KeyValuePair<string, Member>, string>(x => x.Value.Tag)")]
    [Arguments("members.ToLookup(x => (string)x.Value.Name)")]
    [Arguments("members.ToLookup(x => x.Value.Name.Trim())")]
    [Arguments("members.ToLookup(x => x.Key)")]
    [Arguments("members.ToLookup(x => x.Value /* lost */ .Name)")]
    public async Task Other_selectors_are_not_key_swaps(string call)
    {
        var (tree, model) = Snippet.Parse(Harness(call));
        await Assert.That(Errors(model)).IsEmpty();
        await Assert.That(Candidates(tree, model)).IsEmpty();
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

    /// <summary>キー選択の呼び出しを一つ埋め込んだ断片</summary>
    /// <param name="call">Probe.Run が返す呼び出し式</param>
    /// <returns>同名の型や変換を含む C# ソース</returns>
    private static string Harness(string call) =>
        $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Linq;
            public readonly struct Label { public static implicit operator string(Label label) => ""; }
            public sealed class Member
            {
                public string Name { get; init; } = "";
                public string Code = "";
                public ref string Reference => ref Code;
                public string? Alias { get; init; }
                public int Order { get; init; }
                public Label Tag { get; init; }
            }
            public struct Pair { public string Key; public Member Value; }
            public static class Custom
            {
                public static ILookup<TKey, TSource> ToLookup<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, int marker) =>
                    Enumerable.ToLookup(source, keySelector);
            }
            public static class Probe
            {
                static readonly Dictionary<string, Member> members = new();
                static readonly Dictionary<string?, Member> nullableKeys = new();
                static readonly Dictionary<string, dynamic> dynamics = new();
                static readonly Pair[] pairs = [];
                static object Run() => {{call}};
            }
            """;

    /// <summary>断片の意味解析が報告するエラー</summary>
    /// <param name="model">断片の束縛</param>
    /// <returns>否定の検査をコンパイル不能で空にしないためのエラーの列</returns>
    private static Diagnostic[] Errors(SemanticModel model) =>
        [
            .. model
                .Compilation.GetDiagnostics()
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
        ];

    /// <summary>断片からキー選択の演算子が生成する全候補</summary>
    /// <param name="tree">断片の構文木</param>
    /// <param name="model">断片の束縛</param>
    /// <returns>キー選択の取り違えの候補の配列</returns>
    private static MutationCandidate[] Candidates(SyntaxTree tree, SemanticModel model)
    {
        var op = new KeySelectorMutator();
        return
        [
            .. tree.GetRoot()
                .DescendantNodesAndSelf()
                .SelectMany(node => op.Candidates(node, model)),
        ];
    }

    /// <summary>元のソースか変異後のソースの生成物から観測する索引の結果</summary>
    /// <param name="assembly">断片の生成物</param>
    /// <returns>メンバー名で引いた要素のキーの連結</returns>
    private static string Observe(Assembly assembly) =>
        assembly.GetType("Members")!.GetMethod("Observe")!.CreateDelegate<Func<string>>()();
}
