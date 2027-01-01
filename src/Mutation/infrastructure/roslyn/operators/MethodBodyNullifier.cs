using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>member 本体を先頭で早期脱出させて空振りにする変異の生成</summary>
public sealed class MethodBodyNullifier : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        var body = node switch
        {
            MethodDeclarationSyntax method => method.Body,
            LocalFunctionStatementSyntax local => local.Body,
            ConstructorDeclarationSyntax ctor => ctor.Body,
            AccessorDeclarationSyntax
            {
                RawKind: (int)SyntaxKind.GetAccessorDeclaration
                    or (int)SyntaxKind.SetAccessorDeclaration
            } accessor => accessor.Body,
            _ => null,
        };
        if (
            body is null
            || IsTrivialBody(body)
            || model.GetDeclaredSymbol(node) is not IMethodSymbol symbol
        )
        {
            yield break;
        }

        if (
            GuardFor(symbol, body, model) is not { } guard
            || AlreadyReturns(symbol, body, guard, model)
        )
        {
            yield break;
        }

        yield return new MutationCandidate.BodyGuard(
            body,
            guard,
            nameof(MethodBodyNullifier),
            guard.ToString(),
            MutationContexts.IsStaticContext(body)
        )
        {
            Rephrase = () => Rephrasings.GuardedBody(body, guard, symbol.IsAsync),
        };
    }

    /// <summary>戻り値の型に応じた先頭 return の生成(作れなければ不在)</summary>
    private static StatementSyntax? GuardFor(
        IMethodSymbol symbol,
        BlockSyntax body,
        SemanticModel model
    )
    {
        var blocked =
            symbol.ReturnsByRef
            || symbol.ReturnsByRefReadonly
            || symbol.ReturnType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer
            || symbol.Parameters.Any(p => p.RefKind == RefKind.Out);
        if (blocked)
        {
            return null;
        }

        if (IsIterator(body))
        {
            return SyntaxFactory.ParseStatement("yield break;");
        }

        if (symbol.ReturnsVoid || IsAsyncBareTask(symbol))
        {
            return SyntaxFactory.ParseStatement("return;");
        }

        return EmptyReturn(symbol, body, model) ?? SyntaxFactory.ParseStatement("return default;");
    }

    /// <summary>null を返せない文字列か collection を返す member で空の値を返す return(当たらなければ不在)</summary>
    /// <remarks>null を許さないと宣言した戻り値に null を返す変異がテストの不足を示さない理由は型の検査が既に咎めること</remarks>
    private static StatementSyntax? EmptyReturn(
        IMethodSymbol symbol,
        BlockSyntax body,
        SemanticModel model
    )
    {
        var returned = Returned(symbol);
        if (
            returned
            is not { IsReferenceType: true, NullableAnnotation: NullableAnnotation.NotAnnotated }
        )
        {
            return null;
        }

        if (returned.SpecialType == SpecialType.System_String)
        {
            return SyntaxFactory.ParseStatement("return \"\";");
        }

        // 後の検査は member を束縛し直すので先に除くのは collection でない型
        if (
            returned.SpecialType != SpecialType.System_Collections_IEnumerable
            && !returned.AllInterfaces.Any(static type =>
                type.SpecialType == SpecialType.System_Collections_IEnumerable
            )
        )
        {
            return null;
        }

        var empty = SyntaxFactory.ParseStatement("return [];");
        return InPlaceBinding.IsValid(model, body, SyntaxFactory.Block(empty)) ? empty : null;
    }

    /// <summary>return 文が返す値の型(async の member では task の結果の型)</summary>
    private static ITypeSymbol Returned(IMethodSymbol symbol) =>
        symbol is { IsAsync: true, ReturnType: INamedTypeSymbol { TypeArguments: [var result] } }
            ? result
            : symbol.ReturnType;

    /// <summary>挿す return と同じ値を本体が返すだけで挿しても振る舞いが変わらないかの判定</summary>
    private static bool AlreadyReturns(
        IMethodSymbol symbol,
        BlockSyntax body,
        StatementSyntax guard,
        SemanticModel model
    )
    {
        if (
            body.Statements[0] is not ReturnStatementSyntax { Expression: { } value }
            || guard is not ReturnStatementSyntax { Expression: { } inserted }
        )
        {
            return false;
        }

        var constant = model.GetConstantValue(value);
        return inserted switch
        {
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } => constant
                is { HasValue: true, Value: "" }
                || model.GetSymbolInfo(value).Symbol
                    is IFieldSymbol
                    {
                        Name: nameof(string.Empty),
                        ContainingType.SpecialType: SpecialType.System_String
                    },
            CollectionExpressionSyntax => value
                is CollectionExpressionSyntax { Elements.Count: 0 }
                    or InvocationExpressionSyntax
                    {
                        ArgumentList.Arguments.Count: 0,
                        Expression: MemberAccessExpressionSyntax
                        {
                            Name: GenericNameSyntax { Identifier.ValueText: "Empty" }
                        }
                    },
            _ => value.IsKind(SyntaxKind.DefaultLiteralExpression)
                || (constant.HasValue && IsDefault(constant.Value, Returned(symbol))),
        };
    }

    /// <summary>定数が型の既定値かの判定</summary>
    private static bool IsDefault(object? constant, ITypeSymbol type) =>
        constant is null
        || (
            type
                is {
                    IsValueType: true,
                    OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T
                }
            && constant is ValueType
            && constant.Equals(Activator.CreateInstance(constant.GetType()))
        );

    /// <summary>async の Task / ValueTask かの判定</summary>
    private static bool IsAsyncBareTask(IMethodSymbol symbol) =>
        symbol.IsAsync && symbol.ReturnType is INamedTypeSymbol { Arity: 0 };

    /// <summary>yield を含む iterator かの判定</summary>
    private static bool IsIterator(BlockSyntax body) =>
        body.DescendantNodes(n =>
                n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            )
            .OfType<YieldStatementSyntax>()
            .Any();

    /// <summary>空化しても意味のない本体かの判定</summary>
    private static bool IsTrivialBody(BlockSyntax body) =>
        body.Statements.Count == 0
        || body.Statements is [ReturnStatementSyntax { Expression: null }];
}
