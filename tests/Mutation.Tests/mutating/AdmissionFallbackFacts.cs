using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>読めない analyzer 参照があると build の拒否を言えないので、全候補を schemata でなく単体の build へ回すこと</summary>
    /// <param name="content">analyzer として渡す file の中身。不在なら file を置かない</param>
    [Test]
    [Arguments("not an assembly")]
    [Arguments(null)]
    public async Task An_unreadable_analyzer_sends_every_candidate_to_the_build(string? content)
    {
        var directory = Directory.CreateTempSubdirectory("mutation-unreadable-analyzer");
        try
        {
            var path = Path.Combine(directory.FullName, "Broken.dll");
            if (content is not null)
            {
                await File.WriteAllTextAsync(path, content);
            }

            var result = await CollectWithAsync(null, [$"/analyzer:{path}"],
                [("Number.cs", "public class Number\n{\n    public void Run(int n)\n    {\n        System.Console.WriteLine(n);\n    }\n}")],
                ["StatementRemover"]);

            await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["System.Console.WriteLine(n);"]);
            await Assert.That(result.Mutants).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>他の宣言の評価を変え得る field の初期化子の編集も一件ずつ検査し、analyzer の Error を生む編集だけを build へ回すこと</summary>
    [Test]
    public async Task Field_initializer_edits_are_checked_one_by_one()
    {
        var result = await CollectWithAsync(SubtractionRule, [],
            "public class Number\n{\n    private readonly int seed = System.Environment.ProcessorCount + 1;\n"
            + "    private readonly int scale = System.Environment.ProcessorCount * 2;\n    public int Apply() => seed * scale;\n}",
            ["BinaryOperatorMutator"]);

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["System.Environment.ProcessorCount + 1"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).Contains("System.Environment.ProcessorCount * 2");
    }

    /// <summary>参照を消す編集をまとめて全体検査しても、別々の型で Error を生む編集を一件残らず build へ回し、巻き込まれた編集を残すこと</summary>
    [Test]
    public async Task Every_guilty_reference_removal_is_found_among_the_edits_checked_together()
    {
        var result = await CollectWithAsync(UnusedMethodRule, [],
            "public class First { public void Apply(int n) { Count(n); } private void Count(int n) { } }\n"
            + "public class Second { public void Apply(int n) { Tally(n); } private void Tally(int n) { } }\n"
            + "public class Other { public void Log(System.Collections.Generic.List<int> xs) { xs.Add(1); } }",
            ["StatementRemover"]);

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["Count(n);", "Tally(n);"]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["xs.Add(1);"]);
    }
}
