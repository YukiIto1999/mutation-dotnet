using Microsoft.CodeAnalysis;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>単体のリテラル置換だけで失われる変数の使用の検査</summary>
public sealed class LiteralReadRemovalFacts
{
    /// <summary>最後の参照を消す同じ編集が対象の診断設定に従って単体ビルドか切替に分かれること</summary>
    [Test]
    [Arguments("/warnaserror+", true)]
    [Arguments("/nowarn:0219", false)]
    public async Task Last_read_uses_the_projects_effective_diagnostics(
        string option,
        bool rejected
    )
    {
        var directory = Directory.CreateTempSubdirectory("mutation-last-read");
        try
        {
            var root = directory.FullName;
            var file = Path.Combine(root, "Gate.cs");
            await File.WriteAllTextAsync(
                file,
                "class C { public int M() { bool gate = true; return gate ? 1 : 2; } }"
            );
            var args = new List<string> { "/target:library", "/out:Gate.dll", option, file };
            args.AddRange(
                Snippet
                    .References.OfType<PortableExecutableReference>()
                    .Select(r => $"/reference:{r.FilePath}")
            );
            var target = TargetCompilationLoader.Load(
                new CscInvocation(
                    Path.Combine(root, "Gate.csproj"),
                    args,
                    Path.Combine(root, "Gate.dll")
                )
            );
            var policy = new MutationPolicy(
                MutationScope.FromPatterns([]),
                null,
                new HashSet<string>(),
                new HashSet<string>()
            )
            {
                Operators = ["ConditionMutator"],
            };
            var result = await MutationNumbering.CollectAsync(target, policy);
            var edits = rejected ? result.SourceOnly : result.Mutants;
            await Assert
                .That(edits.Select(m => (m.Original, m.Replacement)))
                .IsEquivalentTo([("gate", "true"), ("gate", "false")]);
            await Assert.That(rejected ? result.Mutants : result.SourceOnly).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
