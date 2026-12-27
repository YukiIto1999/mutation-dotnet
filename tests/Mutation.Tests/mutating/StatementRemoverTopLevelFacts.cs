using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>最上位ステートメントの文の除去が確定代入と後続の文に従う検査</summary>
public sealed class StatementRemoverTopLevelFacts
{
    /// <summary>後続の最上位ステートメントで使う変数の確定代入の保持</summary>
    [Test]
    public async Task Throw_omission_cannot_unassign_a_later_top_level_read()
    {
        var candidates = await TopLevelCandidates(
            """
            int value;
            if (args.Length == 0) throw new System.Exception();
            else value = 8;
            return value;
            """
        );
        await Assert
            .That(
                candidates.Any(c =>
                    c.OperatorName == nameof(StatementRemover)
                    && c.Target.ToString() == "throw new System.Exception();"
                )
            )
            .IsFalse();
    }

    /// <summary>最上位ステートメントの return は後続の文を飛ばす場合に限る除去</summary>
    /// <param name="source">最上位ステートメントのプログラム</param>
    /// <param name="removable">return の除去候補を作るべきか</param>
    [Test]
    [Arguments("if (args.Length == 0) return;\nSystem.Console.WriteLine();", true)]
    [Arguments(
        "System.Console.WriteLine();\nif (args.Length == 0) return;\nstatic void Local() { }",
        false
    )]
    public async Task A_top_level_return_is_removed_only_before_a_later_statement(
        string source,
        bool removable
    )
    {
        var candidates = await TopLevelCandidates(source);
        await Assert
            .That(
                candidates.Any(c =>
                    c.OperatorName == nameof(StatementRemover) && c.Target.ToString() == "return;"
                )
            )
            .IsEqualTo(removable);
    }

    /// <summary>最上位ステートメントの実行形式から集めた高速経路と単体ソース経路の候補</summary>
    /// <param name="source">最上位ステートメントのプログラム</param>
    /// <returns>既定の演算子による全候補</returns>
    private static async Task<IReadOnlyList<MutationCandidate>> TopLevelCandidates(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var options = new CSharpCompilationOptions(OutputKind.ConsoleApplication);
        var compilation = CSharpCompilation.Create(
            "TopLevelJump",
            [tree],
            Snippet.References,
            options
        );
        var sourceOnly = new List<MutationCandidate>();
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            compilation.GetSemanticModel(tree),
            CandidateCollector.DefaultOperators,
            MutationPolicy.Everything,
            sourceOnly
        );
        return [.. candidates, .. sourceOnly];
    }
}
