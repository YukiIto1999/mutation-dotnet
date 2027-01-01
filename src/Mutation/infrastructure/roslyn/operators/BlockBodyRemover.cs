using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>for と foreach の本体と catch 節の本体の一連の処理を省く変異</summary>
/// <remarks>
/// ループの見出しと catch の型・フィルターは残す部分
/// while と do の本体と条件か更新式のない for の本体は空にすると終わらないループになりやすいため対象外
/// </remarks>
public sealed class BlockBodyRemover : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node
            is BlockSyntax
            {
                Parent: CommonForEachStatementSyntax or CatchClauseSyntax or ForStatementSyntax
            } block
        && (block.Parent is not ForStatementSyntax loop || Terminates(loop, model))
            ? CompoundBlockRemoval.Candidates(block, model, nameof(BlockBodyRemover))
            : [];

    /// <summary>本体を空にしても条件と更新式だけで終わり得る for かの判定</summary>
    /// <param name="loop">対象の for 文</param>
    /// <param name="model">条件の一定値を判定する意味解析</param>
    /// <returns>更新式があって条件が省略されておらず一定の真でもない場合に真</returns>
    private static bool Terminates(ForStatementSyntax loop, SemanticModel model) =>
        loop.Incrementors.Count > 0
        && loop.Condition is { } condition
        && model.GetConstantValue(condition) is not { HasValue: true, Value: true };
}
