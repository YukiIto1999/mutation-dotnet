using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>条件の評価と反対側の枝を残し、選ばれた枝の一連の処理だけを省く変異</summary>
internal sealed class BranchBodyRemover : IMutationOperator
{
    private static readonly BlockSyntax Empty = SyntaxFactory.Block();

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (node is not BlockSyntax { Parent: IfStatementSyntax or ElseClauseSyntax, Statements.Count: >= 2 } block
            || !HasCompoundBody(block) || block.ContainsDirectives
            || block.DescendantNodes().Any(n => n is YieldStatementSyntax)
            || model.AnalyzeControlFlow(block) is not { Succeeded: true, StartPointIsReachable: true }
            || !InPlaceBinding.IsValid(model, block, Empty))
        {
            yield break;
        }

        yield return new MutationCandidate.StatementSwap(block, static _ => Empty, nameof(BranchBodyRemover), "{}", MutationContexts.IsStaticContext(block));
    }

    private static bool HasCompoundBody(BlockSyntax block)
    {
        var executable = 0;
        for (var i = 0; i < block.Statements.Count; i++)
        {
            if (block.Statements[i] is not (EmptyStatementSyntax or LocalFunctionStatementSyntax) && ++executable == 2) return true;
        }
        return false;
    }
}
