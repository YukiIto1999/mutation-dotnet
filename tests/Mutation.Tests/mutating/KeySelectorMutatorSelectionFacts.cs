using Microsoft.CodeAnalysis;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using static Mutation.Tests.KeySelectorCandidates;

namespace Mutation.Tests;

/// <summary>キーと取り違える keySelector の候補の検査とキー選択に似た対象外の呼び出しが排除されることの検査</summary>
public sealed class KeySelectorMutatorSelectionFacts
{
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

    /// <summary>interface が基底の interface から継承した member とキーの取り違え</summary>
    [Test]
    public async Task A_member_inherited_from_a_base_interface_can_be_mistaken_for_the_key()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            interface INamed { string Name { get; } }
            interface IMember : INamed;
            class C { object Sort(Dictionary<string, IMember> items) => items.OrderBy(x => x.Value.Name); }
            """;
        var (tree, model) = Snippet.Parse(source);
        var candidate = Candidates(tree, model).Single();
        await Assert
            .That(CandidatePatch.Source(candidate))
            .IsEqualTo(source.Replace("x.Value.Name", "x.Key", StringComparison.Ordinal));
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
}
