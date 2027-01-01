using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>複数の文を持つ block を `{}` にする変異の共通の選別</summary>
/// <remarks>単独の文は StatementRemover が扱うため実行する文が二つ以上ある block に限定</remarks>
internal static class CompoundBlockRemoval
{
    /// <summary>置き換え先の空 block</summary>
    private static readonly BlockSyntax Empty = SyntaxFactory.Block();

    /// <summary>空にしても compile できて到達し得る複合 block の候補</summary>
    /// <param name="block">元の構文木上の対象 block</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <param name="operatorName">候補に載せる演算子の名前</param>
    /// <returns>
    /// 除去が成立すれば一件
    /// 未到達・iterator の yield・ディレクティブ・戻り値や確定代入の喪失を含めば空
    /// </returns>
    internal static IEnumerable<MutationCandidate> Candidates(
        BlockSyntax block,
        SemanticModel model,
        string operatorName
    )
    {
        if (
            !HasCompoundBody(block)
            || block.ContainsDirectives
            || block.DescendantNodes().Any(n => n is YieldStatementSyntax)
            || model.AnalyzeControlFlow(block)
                is not { Succeeded: true, StartPointIsReachable: true }
            || !InPlaceBinding.IsValid(model, block, Empty)
        )
        {
            yield break;
        }

        yield return new MutationCandidate.StatementSwap(
            block,
            static _ => Empty,
            operatorName,
            "{}",
            MutationContexts.IsStaticContext(block)
        )
        {
            Rephrase = () => Rephrasings.Emptying(block),
        };
    }

    /// <summary>空文と local 関数を除いた文が二つ以上あるかの判定</summary>
    private static bool HasCompoundBody(BlockSyntax block)
    {
        var executable = 0;
        for (var i = 0; i < block.Statements.Count; i++)
        {
            if (
                block.Statements[i] is not (EmptyStatementSyntax or LocalFunctionStatementSyntax)
                && ++executable == 2
            )
                return true;
        }
        return false;
    }
}
