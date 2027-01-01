using Microsoft.CodeAnalysis;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>build の引数から読み込んだ対象における採番が選別方針に沿うことの検査</summary>
public sealed class NumberingScopeFacts : IDisposable
{
    /// <summary>
    /// 検査する project の directory
    /// 生成物の置き場所はその下の bin
    /// </summary>
    private readonly DirectoryInfo project = Directory.CreateTempSubdirectory("mutation-numbering");

    /// <summary>範囲の glob を出力先でなく project の directory から読んで単体で実行する変異だけの file も落とさないこと</summary>
    [Test]
    public async Task Globs_are_read_from_the_project_and_files_with_only_source_mutants_are_kept()
    {
        const string source = "public static class {0} {{ public const bool Flag = false; }}";
        var result = await CollectAsync(
            ["kept/**"],
            [
                ("kept/Kept.cs", string.Format(null, source, "Kept")),
                ("other/Other.cs", string.Format(null, source, "Other")),
            ]
        );

        await Assert.That(result.Mutants).IsEmpty();
        await Assert
            .That(result.SourceOnly.Select(mutant => Path.GetFileName(mutant.FilePath)))
            .IsEquivalentTo(["Kept.cs"]);
    }

    /// <summary>式を文の形で織り込む変異も再現の鍵と編集は元の式の置き換えで記録すること</summary>
    /// <param name="member">Value += 2 を値の要らない位置に持つ member</param>
    [Test]
    [Arguments("void Bump() { Value += 2; }")]
    [Arguments("void Bump() => Value += 2;")]
    [Arguments("void Bump() { for (; Value < 9; Value += 2) { } }")]
    public async Task Mutants_woven_as_statements_record_the_edit_of_their_expression(string member)
    {
        var source = $"public class Counter {{ int Value; public {member} }}";
        var result = await CollectAsync([], [("Counter.cs", source)], "AssignmentMutator");

        var mutant = result.Mutants.Single();
        var edit = mutant.SourceEdit;
        await Assert.That(mutant.ReferenceKey).IsNotNull();
        await Assert
            .That(source[..edit!.Start] + edit.Text + source[edit.End..])
            .IsEqualTo(source.Replace("+=", "-=", StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public void Dispose() => project.Delete(recursive: true);

    /// <summary>project の directory の下に置いた文書に対する範囲と演算子を絞った採番</summary>
    private async Task<CollectedMutations> CollectAsync(
        string[] globs,
        (string Name, string Text)[] sources,
        params string[] operators
    )
    {
        var output = Path.Combine(project.FullName, "bin", "Subject.dll");
        var arguments = new List<string> { "/target:library", $"/out:{output}" };
        foreach (var (name, text) in sources)
        {
            var file = new FileInfo(Path.Combine(project.FullName, name));
            file.Directory!.Create();
            await File.WriteAllTextAsync(file.FullName, text);
            arguments.Add(file.FullName);
        }

        arguments.AddRange(
            Snippet
                .References.OfType<PortableExecutableReference>()
                .Select(reference => $"/reference:{reference.FilePath}")
        );
        var target = TargetCompilationLoader.Load(
            new CscInvocation(Path.Combine(project.FullName, "Subject.csproj"), arguments, output)
        );
        var policy = new MutationPolicy(
            MutationScope.FromPatterns(globs),
            null,
            new HashSet<string>(),
            new HashSet<string>()
        )
        {
            Operators = operators.Length == 0 ? null : operators,
        };
        return await MutationNumbering.CollectAsync(target, policy);
    }
}
