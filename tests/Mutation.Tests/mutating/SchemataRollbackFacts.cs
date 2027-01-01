using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using static Mutation.Infrastructure.Roslyn.MutationCandidate;

namespace Mutation.Tests;

/// <summary>織り込んだ変異が compile error になったときの巻き戻しの検査</summary>
public sealed class SchemataRollbackFacts
{
    /// <summary>error を帰した変異を隠れていた error が尽きるまで無効化し残りの変異は assembly に残すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Culprits_are_disabled_until_the_errors_they_hid_are_gone()
    {
        const int Depth = 11;
        var directory = Directory.CreateTempSubdirectory("schemata-rollback");
        try
        {
            var target = SchemataCompilerFacts.Target(
                $$"""
                public static class Number
                {
                    public static int Sum(int value) => value{{string.Concat(
                    Enumerable.Range(1, Depth).Select(term => $" + {term}")
                )}};
                    public static int Spread(int left, int right) => left - right;
                }
                """,
                directory.FullName
            );
            var tree = target.SourceTrees.Single();
            var collected = await HidingMutationsAsync(tree, Depth);

            var outcome = SchemataCompiler.Compile(
                target,
                directory.FullName,
                collected,
                mutateMs: 0
            );

            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            await Assert.That(artifact!.SchemataFailure).IsNull();
            await Assert
                .That(string.Join(',', artifact.CompileErrorIds.Select(id => id.Value).Order()))
                .IsEqualTo(string.Join(',', Enumerable.Range(0, Depth)));
            await Assert.That(artifact.Mutants.Count).IsEqualTo(Depth + 1);
            await Assert.That(artifact.SourceOnly).IsEmpty();
            var assembly = System.Reflection.Assembly.Load(
                await File.ReadAllBytesAsync(artifact.Assembly!.Path)
            );
            var spread = assembly.GetType("Number")!.GetMethod("Spread")!;
            await Assert.That((int)spread.Invoke(null, [5, 2])!).IsEqualTo(3);
            assembly
                .GetType($"{MutantSwitchSource.Namespace}.{MutantSwitchSource.ClassName}")!
                .GetMethod("Activate")!
                .Invoke(null, [Depth, long.MaxValue]);
            await Assert.That((int)spread.Invoke(null, [5, 2])!).IsEqualTo(-3);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 深さ分の和をそれぞれ型の合わない式へ包む変異と最後の差を反転する変異の組
    /// 外側の和の型が決まるまで隠れる前者の error
    /// </summary>
    /// <param name="tree">和と差を持つ対象の構文木</param>
    /// <param name="depth">和の項の数</param>
    /// <returns>番号を振った変異とその変異の記録</returns>
    private static async Task<CollectedMutations> HidingMutationsAsync(SyntaxTree tree, int depth)
    {
        var binaries = (await tree.GetRootAsync())
            .DescendantNodes()
            .OfType<BinaryExpressionSyntax>()
            .ToArray();
        // 型の合わない三項の型が決まらない間はそれを含む和の error の発生なし
        (int, MutationCandidate)[] numbered =
        [
            .. binaries[..depth]
                .Select(
                    (sum, id) =>
                        (
                            id,
                            Swap(
                                sum,
                                inner => SyntaxFactory.ParseExpression($"({inner}).ToString()")
                            )
                        )
                ),
            (depth, Swap(binaries[depth], _ => SyntaxFactory.ParseExpression("right - left"))),
        ];
        return new CollectedMutations(
            new Dictionary<SyntaxTree, IReadOnlyList<(int, MutationCandidate)>>
            {
                [tree] = numbered,
            },
            [
                .. numbered.Select(pair => new Mutant(
                    new MutantId(pair.Item1),
                    "swap",
                    tree.FilePath,
                    new SourceSpan(1, 1, 1, 1),
                    "",
                    "",
                    InStaticContext: false
                )),
            ]
        );
    }

    /// <summary>単体での受理を確かめていない式の置き換え</summary>
    private static ExpressionSwap Swap(
        ExpressionSyntax target,
        Func<ExpressionSyntax, ExpressionSyntax> apply
    ) => new(target, apply, "swap", "", inStaticContext: false);
}
