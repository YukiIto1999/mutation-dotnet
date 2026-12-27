using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>元のソースに analyzer の Error があっても、Error の範囲の外の編集を SDK へ回さないこと</summary>
    [Test]
    public async Task Analyzer_errors_in_the_original_route_only_the_edits_that_keep_them()
    {
        var result = await CollectWithAsync(
            SubtractionRule,
            [],
            "public class Number\n{\n    public int Apply(int n) => (n - 1) * 2;\n    public int Twice(int n) => n * 3;\n}",
            ["BinaryOperatorMutator"]
        );
        await Assert
            .That(result.SourceOnly.Select(m => m.Original))
            .IsEquivalentTo(["(n - 1) * 2"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).Contains("n * 3");
    }

    /// <summary>元のソースの型を compiler が解決できなければ、その型に触れない編集も SDK へ回すこと</summary>
    [Test]
    public async Task Unresolved_types_in_the_original_route_every_edit()
    {
        var result = await CollectWithAsync(
            null,
            [],
            "public class Number\n{\n    public Missing Value;\n    public int Apply(int n) => n + 1;\n}",
            ["BinaryOperatorMutator"]
        );
        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants).IsEmpty();
    }
}
