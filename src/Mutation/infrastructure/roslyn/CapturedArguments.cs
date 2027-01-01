using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>書かれた文字列をコンパイラが別の引数の値にする引数の判定</summary>
/// <remarks>
/// <c>CallerArgumentExpression</c> の parameter を省いた呼び出しが受け取るのは対象の引数の source の文字列
/// その引数の中へ schemata を織り込むとどの変異も有効でない場合でも渡るのは織り込み後の文字列
/// そのため元の program とは違う動き
/// </remarks>
internal static class CapturedArguments
{
    /// <summary>文字列を値にされる引数の中にあるかの判定</summary>
    /// <param name="node">元の構文木の node</param>
    /// <param name="model">対象ファイルの意味解析</param>
    /// <returns>この node を書き換えると別の引数の値も変わるなら真</returns>
    public static bool Contain(SyntaxNode node, SemanticModel model)
    {
        // operation は member の全体を組み立てるので求めるのは文字列を受け取る parameter を持つ呼び出しの中だけ
        if (
            !node.Ancestors()
                .TakeWhile(ancestor => ancestor is not BaseTypeDeclarationSyntax)
                .Any(ancestor => CallsIn(ancestor, model).Any(Captures))
        )
        {
            return false;
        }

        var start = node.AncestorsAndSelf()
            .Select(ancestor => model.GetOperation(ancestor))
            .FirstOrDefault(operation => operation is not null);
        for (var current = start; current is not null; current = current.Parent)
        {
            if (IsCaptured(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>構文 node が表す呼び出しか null 条件演算子の後に続く呼び出しの相手</summary>
    private static IEnumerable<ISymbol?> CallsIn(SyntaxNode node, SemanticModel model) =>
        node switch
        {
            ConditionalAccessExpressionSyntax access => access
                .WhenNotNull.DescendantNodesAndSelf()
                .OfType<InvocationExpressionSyntax>()
                .Select(call => model.GetSymbolInfo(call).Symbol),
            InitializerExpressionSyntax
            {
                RawKind: (int)SyntaxKind.CollectionInitializerExpression
            } elements => elements.Expressions.Select(element =>
                model.GetCollectionInitializerSymbolInfo(element).Symbol
            ),
            InvocationExpressionSyntax
            or BaseObjectCreationExpressionSyntax
            or ElementAccessExpressionSyntax
            or ConstructorInitializerSyntax
            or PrimaryConstructorBaseTypeSyntax => [model.GetSymbolInfo(node).Symbol],
            _ => [],
        };

    /// <summary>別の引数の文字列を受け取る parameter を持つか</summary>
    private static bool Captures(ISymbol? callee) =>
        callee switch
        {
            IMethodSymbol method => method.Parameters.Any(parameter =>
                CapturedBy(parameter) is not null
            ),
            IPropertySymbol indexer => indexer.Parameters.Any(parameter =>
                CapturedBy(parameter) is not null
            ),
            _ => false,
        };

    /// <summary>operation の値の書かれ方を同じ呼び出しで省かれた引数が受け取るかの判定</summary>
    private static bool IsCaptured(IOperation operation) =>
        operation.Parent switch
        {
            _ when operation is IArgumentOperation argument => IsReadBy(argument),
            IConditionalAccessOperation access when access.Operation == operation => access
                .WhenNotNull.DescendantsAndSelf()
                .OfType<IArgumentOperation>()
                .Any(argument =>
                    argument.Value is IConditionalAccessInstanceOperation && IsReadBy(argument)
                ),
            _ => false,
        };

    /// <summary>引数の書かれ方を同じ呼び出しで省かれた引数が受け取るかの判定</summary>
    private static bool IsReadBy(IArgumentOperation argument) =>
        argument
            .Parent!.ChildOperations.OfType<IArgumentOperation>()
            .Any(other =>
                other.ArgumentKind is ArgumentKind.DefaultValue
                && other.Parameter is { } parameter
                && CapturedBy(parameter) == argument.Parameter?.Name
            );

    /// <summary>parameter が文字列を受け取る相手の parameter の名前(受け取らなければ不在)</summary>
    private static string? CapturedBy(IParameterSymbol parameter) =>
        parameter
            .GetAttributes()
            .Where(attribute =>
                attribute.AttributeClass
                    is {
                        Name: "CallerArgumentExpressionAttribute",
                        ContainingNamespace:
                        {
                            Name: "CompilerServices",
                            ContainingNamespace:
                            {
                                Name: "Runtime",
                                ContainingNamespace:
                                { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                            }
                        }
                    }
            )
            .Select(attribute =>
                attribute.ConstructorArguments is [{ Value: string name }] ? name : null
            )
            .FirstOrDefault();
}
