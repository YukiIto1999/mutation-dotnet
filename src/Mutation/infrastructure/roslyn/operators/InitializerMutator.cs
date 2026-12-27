using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>初期化子を除いた配列やオブジェクトの状態を検査する変異の生成</summary>
public sealed class InitializerMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        Func<ExpressionSyntax, ExpressionSyntax>? apply = node switch
        {
            ArrayCreationExpressionSyntax
            {
                Initializer: { Expressions.Count: > 0, ContainsDirectives: false }
            } array when HasInferredVectorLength(array.Type) => static visited =>
                EmptyArray((ArrayCreationExpressionSyntax)visited),
            InitializerExpressionSyntax declaration when IsDeclaredVector(declaration, model) =>
                static visited => ((InitializerExpressionSyntax)visited).WithExpressions(default),
            ObjectCreationExpressionSyntax
            {
                Initializer:
                { RawKind: (int)SyntaxKind.CollectionInitializerExpression, Expressions.Count: > 0 }
            } => static visited => WithoutInitializer((BaseObjectCreationExpressionSyntax)visited),
            BaseObjectCreationExpressionSyntax
            {
                Initializer:
                {
                    RawKind: (int)SyntaxKind.ObjectInitializerExpression,
                    Expressions.Count: > 0,
                    ContainsDirectives: false
                }
            } => static visited => WithoutInitializer((BaseObjectCreationExpressionSyntax)visited),
            CollectionExpressionSyntax { Elements.Count: > 0 } => _ =>
                SyntaxFactory.CollectionExpression(),
            _ => null,
        };
        if (apply is null)
        {
            yield break;
        }

        var expression = (ExpressionSyntax)node;
        var replacement = apply(expression);
        var removed = expression switch
        {
            InitializerExpressionSyntax declaration => declaration,
            ArrayCreationExpressionSyntax array => array.Initializer,
            BaseObjectCreationExpressionSyntax
            {
                Initializer: { RawKind: (int)SyntaxKind.ObjectInitializerExpression } initializer
            } => initializer,
            _ => null,
        };
        if (removed is not null && !InPlaceBinding.IsValid(model, expression, replacement))
        {
            yield break;
        }

        var sourceOnly = expression switch
        {
            InitializerExpressionSyntax => "array-declaration-initializer",
            BaseObjectCreationExpressionSyntax creation
                when removed is not null && !HasStableSchemataContext(creation) =>
                "object-initializer-context",
            CollectionExpressionSyntax collection
                when !KeepsSchemataBinding(model, collection, replacement) =>
                "collection-expression-context",
            _ => null,
        };
        if (
            sourceOnly == "collection-expression-context"
            && !InPlaceBinding.IsValid(model, expression, replacement)
        )
        {
            yield break;
        }

        yield return new MutationCandidate.ExpressionSwap(
            expression,
            apply,
            nameof(InitializerMutator),
            replacement.NormalizeWhitespace().ToString(),
            MutationContexts.IsStaticContext(expression)
        )
        {
            SourceOnlyReason = sourceOnly,
        };
    }

    /// <summary>宣言で型が決まる一次元配列の空でない初期化子の識別</summary>
    private static bool IsDeclaredVector(
        InitializerExpressionSyntax initializer,
        SemanticModel model
    ) =>
        initializer
            is {
                RawKind: (int)SyntaxKind.ArrayInitializerExpression,
                Expressions.Count: > 0,
                ContainsDirectives: false,
                Parent: EqualsValueClauseSyntax
                {
                    Parent: VariableDeclaratorSyntax
                    {
                        Parent: VariableDeclarationSyntax declaration
                    }
                }
            }
        && declaration.Parent
            is LocalDeclarationStatementSyntax
                or ForStatementSyntax
                or FieldDeclarationSyntax
        && model.GetTypeInfo(declaration.Type).Type is IArrayTypeSymbol { Rank: 1 };

    /// <summary>要素の除去で外側の長さだけがゼロになる配列型の判定</summary>
    /// <param name="type">宣言型か配列生成の型</param>
    /// <returns>外側が一次元で長さの明示がなければ真</returns>
    private static bool HasInferredVectorLength(ArrayTypeSyntax type) =>
        type.RankSpecifiers is [{ Sizes: [OmittedArraySizeExpressionSyntax] }, ..];

    /// <summary>三項化した collection 式が元の位置で同じ型に束縛されるかの判定</summary>
    /// <param name="model">元の構文木の意味解析</param>
    /// <param name="collection">元の collection 式</param>
    /// <param name="replacement">要素を除いた collection 式</param>
    /// <returns>schemata と同じ形の三項式が error なく元と同じ型になれば真</returns>
    /// <remarks>型引数を推論する呼び出しの引数では、自然な型を持たない三項式が推論の手掛かりを消す</remarks>
    private static bool KeepsSchemataBinding(
        SemanticModel model,
        CollectionExpressionSyntax collection,
        ExpressionSyntax replacement
    )
    {
        var woven = SyntaxFactory.ParenthesizedExpression(
            SyntaxFactory.ConditionalExpression(
                SyntaxFactory.ParseExpression("global::System.Object.Equals(null, null)"),
                SyntaxFactory.ParenthesizedExpression(replacement),
                SyntaxFactory.ParenthesizedExpression(collection.WithoutTrivia())
            )
        );
        return InPlaceBinding.TryBindExpression(model, collection, woven, out var reason)
            && reason is null;
    }

    /// <summary>三項化が外側の呼び出しやラムダの型推論に介入しない生成式の文脈</summary>
    /// <param name="creation">初期化子を含む生成式</param>
    /// <returns>生成式の利用先が宣言済みの型で決まる場合に真</returns>
    private static bool HasStableSchemataContext(BaseObjectCreationExpressionSyntax creation) =>
        creation.Parent switch
        {
            EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax or PropertyDeclarationSyntax
            } => true,
            ArrowExpressionClauseSyntax
            {
                Parent: MethodDeclarationSyntax
                    or LocalFunctionStatementSyntax
                    or PropertyDeclarationSyntax
                    or AccessorDeclarationSyntax
            } => true,
            ReturnStatementSyntax => creation
                .Ancestors()
                .FirstOrDefault(node =>
                    node
                        is AnonymousFunctionExpressionSyntax
                            or BaseMethodDeclarationSyntax
                            or LocalFunctionStatementSyntax
                            or AccessorDeclarationSyntax
                )
                is BaseMethodDeclarationSyntax
                    or LocalFunctionStatementSyntax
                    or AccessorDeclarationSyntax,
            _ => false,
        };

    /// <summary>配列生成の空初期化子への置き換え</summary>
    /// <param name="creation">長さを要素数から求める配列生成式</param>
    /// <returns>外側の要素数がゼロの配列生成式</returns>
    private static ArrayCreationExpressionSyntax EmptyArray(
        ArrayCreationExpressionSyntax creation
    ) =>
        creation.WithInitializer(
            SyntaxFactory.InitializerExpression(SyntaxKind.ArrayInitializerExpression)
        );

    /// <summary>構築方法を維持した初期化子の全体除去</summary>
    /// <param name="creation">元の引数を持つ生成式</param>
    /// <returns>同じ引数で構築する初期化子のない生成式</returns>
    private static BaseObjectCreationExpressionSyntax WithoutInitializer(
        BaseObjectCreationExpressionSyntax creation
    )
    {
        var withoutInitializer = creation.WithInitializer(null);
        return
            withoutInitializer
                is ObjectCreationExpressionSyntax { ArgumentList: null } explicitCreation
            ? explicitCreation.WithArgumentList(SyntaxFactory.ArgumentList())
            : withoutInitializer;
    }
}
