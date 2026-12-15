using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>条件の評価と反対側の枝を残し、選ばれた枝の一連の処理だけを省く変異</summary>
internal sealed class BranchBodyRemover : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node is BlockSyntax { Parent: IfStatementSyntax or ElseClauseSyntax } block
            ? CompoundBlockRemoval.Candidates(block, model, nameof(BranchBodyRemover))
            : [];
}
