using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>警告を Error にする project でも、別の書き方で build を通る変異は切替 DLL で実行し、単体の編集にその書き方を記録すること</summary>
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
        var result = await CollectWithAsync(null, ["/nullable:enable", "/warnaserror+"], [("Number.cs", source)], ["ConditionMutator", "MethodBodyNullifier"]);
        var edited = result.Mutants.Select(mutant => mutant.SourceEdit!).Select(edit => source[..edit.Start] + edit.Text + source[edit.End..]).ToArray();
        await Assert.That(result.SourceOnly).IsEmpty();
        await Assert.That(result.Mutants.Select(mutant => mutant.Replacement)).IsEquivalentTo(["true", "false", "return \"\";", "return [];"]);
        await Assert.That(edited.Count(text => text.Contains("if (n > 1)", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(result.Mutants.Select(mutant => mutant.ReferenceKey).Distinct().Count()).IsEqualTo(4);
    }

    /// <summary>別の書き方も拒否される変異は、演算子の編集のまま単体の source で検査すること</summary>
    [Test]
    public async Task Edits_rejected_in_both_forms_keep_the_operator_edit()
    {
        var result = await CollectWithAsync(null, ["/nullable:enable", "/warnaserror+"],
            [("Number.cs", "public static class Number\n{\n    public static object Make(int n)\n    {\n        return n;\n    }\n}")], ["MethodBodyNullifier"]);
        await Assert.That(result.Mutants).IsEmpty();
        await Assert.That(result.SourceOnly.Select(mutant => mutant.SourceEdit!.Length)).IsEquivalentTo([0]);
    }
}
