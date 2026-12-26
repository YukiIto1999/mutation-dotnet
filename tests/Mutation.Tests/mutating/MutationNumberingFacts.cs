using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>選別で外れた文書の static 初期化の扱いの検査</summary>
public sealed class MutationNumberingFacts
{
    /// <summary>
    /// 変異させない文書でも、その static 初期化から変異へ届く実行を初期化への帰属と見分けられるよう計装の材料を残し、
    /// 帰属を必要としない走査では文書ごと外すこと
    /// </summary>
    /// <param name="aggregate">個別テストや初期化への帰属を必要としない走査か</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_unselected_document_keeps_its_static_initializers_only_when_coverage_is_attributed(bool aggregate)
    {
        var options = CSharpParseOptions.Default;
        SyntaxTree Annotated(string source, string name)
        {
            var parsed = CSharpSyntaxTree.ParseText(source, options, path: "/work/" + name);
            return parsed.WithRootAndOptions(StaticContextRewriter.Annotate(parsed.GetRoot()), options);
        }

        var seeded = Annotated("public static class Seeded { public static readonly int Value = Compute(); private static int Compute() => 1; }", "Seeded.cs");
        var plain = Annotated("public static class Plain { public static int Read() => 1; }", "Plain.cs");
        var target = new LoadedTarget(
            CSharpCommandLineParser.Default.Parse(["/target:library", "/out:Subject.dll"], "/work", sdkDirectory: null),
            CSharpCompilation.Create("Subject", [seeded, plain], Snippet.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)),
            [seeded, plain], options, "/work/Subject.dll") { AggregateCoverageOnly = aggregate };
        var policy = new MutationPolicy(MutationScope.FromPatterns(["Selected.cs"]), null, new HashSet<string>(), new HashSet<string>());

        var collected = await MutationNumbering.CollectAsync(target, policy);

        await Assert.That(collected.Mutants).IsEmpty();
        await Assert.That(collected.NumberedByTree.Keys).IsEquivalentTo(aggregate ? [] : new[] { seeded });
        await Assert.That(string.Join(',', collected.StaticTypesByTree.Values.SelectMany(types => types.Values))).IsEqualTo(aggregate ? "" : "int");
    }
}
