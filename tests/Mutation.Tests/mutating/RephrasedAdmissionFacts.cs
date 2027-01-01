using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>警告を Error にする project でも別の書き方で build を通る変異は切替 DLL で実行し単体の編集にその書き方を記録すること</summary>
    [Test]
    public async Task Edits_rejected_for_leftover_code_are_admitted_in_another_form()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            public static class Number
            {
                public static async Task<string> Text(int n)
                {
                    await Task.Yield();
                    if (n > 1) return "many";
                    return n.ToString();
                }
                public static IReadOnlyList<int> Digits(int n)
                {
                    return new List<int> { n };
                }
            }
            """;
        var result = await CollectWithAsync(
            null,
            ["/nullable:enable", "/warnaserror+"],
            [("Number.cs", source)],
            ["ConditionMutator", "MethodBodyNullifier"]
        );
        var edited = result
            .Mutants.Select(mutant => mutant.SourceEdit!)
            .Select(edit => source[..edit.Start] + edit.Text + source[edit.End..])
            .ToArray();
        await Assert.That(result.SourceOnly).IsEmpty();
        await Assert
            .That(result.Mutants.Select(mutant => mutant.Replacement))
            .IsEquivalentTo(["true", "false", "return \"\";", "return [];"]);
        await Assert
            .That(edited.Count(text => text.Contains("if (n > 1)", StringComparison.Ordinal)))
            .IsEqualTo(1);
        await Assert
            .That(result.Mutants.Select(mutant => mutant.ReferenceKey).Distinct().Count())
            .IsEqualTo(4);
    }

    /// <summary>通常の条件に続けて採番する stackalloc を含む条件についても到達しないコードを残さない編集を記録すること</summary>
    [Test]
    public async Task Source_only_conditions_keep_their_own_rephrased_edits_after_fast_rows()
    {
        const string source = """
            public class C
            {
                int Pick(bool flag) => flag ? 1 : 2;
                bool Test(System.ReadOnlySpan<int> values) => values.Length > 1;
                int Read()
                {
                    if (Test(stackalloc int[] { 1 })) return 3;
                    return 4;
                }
            }
            """;
        var result = await CollectWithAsync(
            null,
            ["/warnaserror+"],
            [("C.cs", source)],
            ["ConditionMutator"]
        );
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["flag", "flag"]);
        await Assert.That(result.SourceOnly.Select(m => m.Id.Value)).IsEquivalentTo([2, 3]);
        var edits = result.SourceOnly.ToDictionary(
            m => m.Replacement,
            m => m.SourceEdit!,
            StringComparer.Ordinal
        );
        var taken = edits["true"];
        var skipped = edits["false"];
        await Assert
            .That(source[..taken.Start] + taken.Text + source[taken.End..])
            .IsEqualTo(
                source.Replace(
                    "if (Test(stackalloc int[] { 1 })) return 3;\n        return 4;",
                    "return 3;",
                    StringComparison.Ordinal
                )
            );
        await Assert
            .That(source[..skipped.Start] + skipped.Text + source[skipped.End..])
            .DoesNotContain("return 3;");
    }

    /// <summary>別の書き方も拒否される変異では残骸の警告ではない拒否の理由を得られるように別の書き方の編集を単体の source で検査すること</summary>
    [Test]
    public async Task Edits_rejected_in_both_forms_are_checked_in_the_form_without_leftover_code()
    {
        const string source =
            "public static class Number\n{\n    public static object Make(int n)\n    {\n        return n;\n    }\n}";
        var result = await CollectWithAsync(
            null,
            ["/nullable:enable", "/warnaserror+"],
            [("Number.cs", source)],
            ["MethodBodyNullifier"]
        );
        await Assert.That(result.Mutants).IsEmpty();
        var edited = result
            .SourceOnly.Select(mutant => mutant.SourceEdit!)
            .Select(edit => source[..edit.Start] + edit.Text + source[edit.End..])
            .ToArray();
        await Assert.That(edited).HasSingleItem();
        await Assert.That(edited[0]).DoesNotContain("return n;");
    }
}
