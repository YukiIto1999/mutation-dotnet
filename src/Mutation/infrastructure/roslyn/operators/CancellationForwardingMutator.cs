using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>呼び出し元の取消通知を下流の値引数へ渡し忘れる変異の明示指定用の演算子</summary>
public sealed class CancellationForwardingMutator : IMutationOperator
{
    private const string TokenType = "System.Threading.CancellationToken";
    private const string Lost = "global::" + TokenType + ".None";
    private static readonly ExpressionSyntax None = SyntaxFactory.ParseExpression(Lost);

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node
                is not ArgumentSyntax
                {
                    Expression: IdentifierNameSyntax name,
                    Parent.Parent: InvocationExpressionSyntax
                } argument
            || model.GetOperation(argument)
                is not IArgumentOperation
                {
                    ArgumentKind: ArgumentKind.Explicit,
                    Parent: IInvocationOperation,
                    Parameter: { RefKind: RefKind.None } destination,
                    Value: IParameterReferenceOperation
                    {
                        Parameter: { RefKind: RefKind.None } source
                    },
                }
            || source.Type.Name != nameof(CancellationToken)
            || !SymbolEqualityComparer.Default.Equals(source.Type, destination.Type)
            || !source.Type.Locations.All(location => location.IsInMetadata)
            || !SymbolEqualityComparer.Default.Equals(
                source.Type,
                model.Compilation.GetTypeByMetadataName(TokenType)
            )
        )
        {
            return [];
        }

        return
        [
            new MutationCandidate.ExpressionSwap(
                name,
                _ => None,
                nameof(CancellationForwardingMutator),
                Lost,
                MutationContexts.IsStaticContext(name)
            ),
        ];
    }
}
