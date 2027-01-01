using System.Reflection;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>
/// string.Empty の置換の検査
/// 空文字列の判定を個別の条件に分解する処理の検査
/// </summary>
public sealed class StringEmptyMutatorFacts
{
    /// <summary>置換ごとの結果を文字列で観測する断片</summary>
    private const string Source = """
        public static class C
        {
            public static object Pad(string p) => string.Empty + p;
            public static object Missing(string m) => string.IsNullOrEmpty(m);
            public static object Blank(string b) => string.IsNullOrWhiteSpace(b);
            public static object Fallback(string f) => string.IsNullOrWhiteSpace(f ?? "x");
        }
        """;

    /// <summary>単体編集と schemata で同じ置換だけを有効にした場合の結果</summary>
    /// <param name="replacement">報告される置換後の式</param>
    /// <param name="witness">差を観測する公開メソッド名</param>
    /// <param name="input">メソッドへ渡す文字列</param>
    /// <param name="baseline">変異が無効な場合の結果</param>
    /// <param name="mutated">置換した場合の結果</param>
    [Test]
    [Arguments("\"MUTATED\"", "Pad", "x", "x", "MUTATEDx")]
    [Arguments("(m != null)", "Missing", null, "True", "False")]
    [Arguments("(m != \"\")", "Missing", "", "True", "False")]
    [Arguments("(b != null)", "Blank", null, "True", "False")]
    [Arguments("(b != \"\")", "Blank", "", "True", "False")]
    [Arguments("(b.Trim() != \"\")", "Blank", " ", "True", "False")]
    [Arguments("((f ?? \"x\").Trim() != \"\")", "Fallback", " ", "True", "False")]
    public async Task Each_replacement_changes_only_its_condition(
        string replacement,
        string witness,
        string? input,
        string baseline,
        string mutated
    )
    {
        var (tree, model) = Snippet.Parse(Source);
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything
        );
        var (id, candidate) = candidates
            .Select((candidate, id) => (id, candidate))
            .Single(pair =>
                pair.candidate.OperatorName == nameof(StringEmptyMutator)
                && pair.candidate.ReplacementText == replacement
            );
        var patch = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        var edited = Source[..patch.Start] + patch.Text + Source[patch.End..];
        await Assert
            .That(Snippet.Inspect(model.Compilation, item => Run(item, witness, input)))
            .IsEqualTo(baseline);
        await Assert
            .That(
                Snippet.Inspect(
                    Snippet.Parse(edited).Model.Compilation,
                    item => Run(item, witness, input)
                )
            )
            .IsEqualTo(mutated);

        var (assembly, _) = Snippet.EmitWithSchemata(Source);
        await Assert.That(Run(assembly, witness, input)).IsEqualTo(baseline);
        assembly
            .GetType("MutationInjected.MutantSwitch")!
            .GetMethod("Activate")!
            .Invoke(null, [id, long.MaxValue]);
        await Assert.That(Run(assembly, witness, input)).IsEqualTo(mutated);
    }

    /// <summary>同名の独自型の member・nameof・定数の引数を変えず System.String に解決する参照だけを置換</summary>
    [Test]
    public async Task Only_System_String_members_with_varying_arguments_are_replaced()
    {
        const string source = """
            using static System.String;

            namespace N
            {
                public class String
                {
                    public static string Empty = "x";
                    public static bool IsNullOrEmpty(string s) => s == null;
                }

                public static class Strings
                {
                    public static string Empty => "y";
                    public static bool IsNullOrWhiteSpace(string s) => s == null;
                }

                public class C
                {
                    string A() => String.Empty;
                    bool B(string s) => String.IsNullOrEmpty(s);
                    bool D(string s) => Strings.IsNullOrWhiteSpace(s);
                    string E() => Strings.Empty;
                    string F() => System.String.Empty;
                    bool G(string s) => string.IsNullOrEmpty(s);
                    string H() => nameof(string.Empty);
                    bool I() => string.IsNullOrEmpty("a");
                    string K() => Empty;
                }
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var sourceOnly = new List<MutationCandidate>();
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything,
            sourceOnly
        );
        var replaced = candidates
            .Concat(sourceOnly)
            .Where(c => c.OperatorName == nameof(StringEmptyMutator))
            .Select(c =>
                $"{c.Target.Ancestors().OfType<MethodDeclarationSyntax>().First().Identifier.ValueText}:{c.ReplacementText}"
            )
            .ToArray();
        await Assert
            .That(replaced)
            .IsEquivalentTo(["F:\"MUTATED\"", "G:(s != null)", "G:(s != \"\")", "K:\"MUTATED\""]);
    }

    /// <summary>対象メソッドを実行した結果の観測</summary>
    /// <param name="assembly">対照か変異後の assembly</param>
    /// <param name="method">クラス C の公開 static メソッド名</param>
    /// <param name="input">メソッドへ渡す文字列</param>
    /// <returns>戻り値の文字列表現</returns>
    private static string Run(Assembly assembly, string method, string? input) =>
        assembly.GetType("C")!.GetMethod(method)!.Invoke(null, [input])!.ToString()!;
}
