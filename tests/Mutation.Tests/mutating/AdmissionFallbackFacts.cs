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

            var result = await CollectWithAsync(
                null,
                [$"/analyzer:{path}"],
                [
                    (
                        "Number.cs",
                        "public class Number\n{\n    public void Run(int n)\n    {\n        System.Console.WriteLine(n);\n    }\n}"
                    ),
                ],
                ["StatementRemover"]
            );

            await Assert
                .That(result.SourceOnly.Select(m => m.Original))
                .IsEquivalentTo(["System.Console.WriteLine(n);"]);
            await Assert.That(result.Mutants).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>診断の設定を読めなければ、候補の受け入れを確定せず SDK に回すこと</summary>
    [Test]
    public async Task Missing_analyzer_configuration_sends_the_candidate_to_the_build()
    {
        var result = await CollectWithAsync(
            null,
            ["/analyzerconfig:missing.editorconfig"],
            "public class Number { public int Apply(int n) => n + 1; }",
            ["BinaryOperatorMutator"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Original)).IsEquivalentTo(["n + 1"]);
        await Assert.That(result.Mutants).IsEmpty();
    }

    /// <summary>他の宣言の評価を変え得る field の初期化子の編集も一件ずつ検査し、analyzer の Error を生む編集だけを build へ回すこと</summary>
    [Test]
    public async Task Field_initializer_edits_are_checked_one_by_one()
    {
        var result = await CollectWithAsync(
            SubtractionRule,
            [],
            "public class Number\n{\n    private readonly int seed = System.Environment.ProcessorCount + 1;\n"
                + "    private readonly int scale = System.Environment.ProcessorCount * 2;\n    public int Apply() => seed * scale;\n}",
            ["BinaryOperatorMutator"]
        );

        await Assert
            .That(result.SourceOnly.Select(m => m.Original))
            .IsEquivalentTo(["System.Environment.ProcessorCount + 1"]);
        await Assert
            .That(result.Mutants.Select(m => m.Original))
            .Contains("System.Environment.ProcessorCount * 2");
    }

    /// <summary>参照を消す編集をまとめて全体検査しても、別々の型で Error を生む編集を一件残らず build へ回し、巻き込まれた編集と、Error にならない警告のある型の編集を残すこと</summary>
    /// <param name="second">二つ目の Error を生む編集のある型</param>
    /// <param name="noted">警告のある型の、二つ目の型から指される宣言</param>
    /// <param name="guilty">二つ目の Error を生む編集の元の文</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(
        "public class Second { public void Apply(int n) { Tally(n); } private void Tally(int n) { } }",
        "",
        "Tally(n);"
    )]
    [Arguments(
        "public class Second { public void Apply(System.Action<string> log) { log(nameof(Note)); } }",
        "internal static void Note() { }",
        "log(nameof(Note));"
    )]
    public async Task Every_guilty_reference_removal_is_found_among_the_edits_checked_together(
        string second,
        string noted,
        string guilty
    )
    {
        var result = await CollectWithAsync(
            UnusedMethodRule,
            [],
            $$"""
            using static Other;
            public class First { public void Apply(int n) { Count(n); } private void Count(int n) { } }
            {{second}}
            public class Other
            {
                private int unread;
                public void Log(System.Collections.Generic.List<int> xs) { xs.Add(1); }
                {{noted}}
            }
            """,
            ["StatementRemover"]
        );

        await Assert
            .That(result.SourceOnly.Select(m => m.Original))
            .IsEquivalentTo(["Count(n);", guilty]);
        await Assert.That(result.Mutants.Select(m => m.Original)).IsEquivalentTo(["xs.Add(1);"]);
    }

    /// <summary>参照を消すと別の overload に結び付く編集は、呼ばれなくなった宣言の Error で build へ回し、結び付きの変わらない編集は残すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_removal_that_binds_to_another_overload_is_checked_alone()
    {
        var result = await CollectWithAsync(
            UnusedMethodRule,
            [],
            "public class Number { public void Apply(string a, object b) { Of(a ?? b); } public void Of(string n) { } private void Of(object n) { } }",
            ["NullCoalesceMutator"]
        );

        await Assert.That(result.SourceOnly.Select(m => m.Replacement)).IsEquivalentTo(["a"]);
        await Assert.That(result.Mutants.Select(m => m.Replacement)).IsEquivalentTo(["b"]);
    }
}
