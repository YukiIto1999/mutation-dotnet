using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>オブジェクト初期化子の中の、変数のメンバーを同名のメンバーへそのまま写す代入の検出</summary>
internal static class InitializerCopies
{
    /// <summary>変換を挟まず同名の格納先へ直接転記する初期化子の要素</summary>
    /// <param name="initializer">転記を探すオブジェクト初期化子</param>
    /// <param name="model">左右のメンバーを識別する意味解析</param>
    /// <returns>各転記の位置と転記元の変数と転記先のメンバー</returns>
    internal static IEnumerable<(int Index, ISymbol Receiver, ISymbol Destination)> Copies(
        InitializerExpressionSyntax initializer,
        SemanticModel model
    )
    {
        for (var index = 0; index < initializer.Expressions.Count; index++)
        {
            var expression = initializer.Expressions[index];
            if (
                expression
                    is AssignmentExpressionSyntax
                    {
                        Left: IdentifierNameSyntax,
                        Right: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax }
                    }
                && model.GetOperation(expression)
                    is ISimpleAssignmentOperation
                    {
                        Target: IMemberReferenceOperation
                        {
                            Instance: IInstanceReferenceOperation
                            {
                                ReferenceKind: InstanceReferenceKind.ImplicitReceiver
                            }
                        } target,
                        Value: IMemberReferenceOperation source
                    }
                && target.Member.Name == source.Member.Name
                && Receiver(source.Instance) is { } receiver
                && PlainStorage(source.Member, writing: false)
                && PlainStorage(target.Member, writing: true)
            )
            {
                yield return (index, receiver, target.Member);
            }
        }
    }

    /// <summary>別のアクセサーを呼び出さずに読める転記元の変数</summary>
    /// <param name="operation">右辺のプロパティを持つインスタンスの参照</param>
    /// <returns>値渡しの引数か通常のローカル変数のシンボル</returns>
    private static ISymbol? Receiver(IOperation? operation) =>
        operation switch
        {
            IParameterReferenceOperation { Parameter.RefKind: RefKind.None } parameter =>
                parameter.Parameter,
            ILocalReferenceOperation { Local.RefKind: RefKind.None } local => local.Local,
            _ => null,
        };

    /// <summary>転記の省略に同期処理や任意のアクセサー呼び出しを含めないための格納先の制限</summary>
    /// <param name="member">転記元か転記先に束縛されたメンバー</param>
    /// <param name="writing">転記先への書き込みの指定</param>
    /// <returns>通常のフィールドアクセスとして扱える場合に真</returns>
    private static bool PlainStorage(ISymbol member, bool writing) =>
        member switch
        {
            IFieldSymbol
            {
                IsStatic: false,
                IsVolatile: false,
                IsFixedSizeBuffer: false,
                RefKind: RefKind.None
            } field => !writing || !field.IsReadOnly,
            IPropertySymbol property => AutoAccessor(
                property,
                writing ? property.SetMethod : property.GetMethod
            ),
            _ => false,
        };

    /// <summary>転記で実行するアクセサーがソース上の非仮想の自動実装であることの判定</summary>
    /// <param name="property">転記元か転記先のプロパティ</param>
    /// <param name="accessor">転記で実行する読み取りまたは書き込みのメソッド</param>
    /// <returns>ユーザー定義の処理を呼び出さない場合に真</returns>
    private static bool AutoAccessor(IPropertySymbol property, IMethodSymbol? accessor) =>
        property
            is {
                IsStatic: false,
                IsVirtual: false,
                IsOverride: false,
                IsAbstract: false,
                RefKind: RefKind.None
            }
        && property.ContainingType.TypeKind is TypeKind.Class or TypeKind.Struct
        && property.PartialDefinitionPart is null
        && property.PartialImplementationPart is null
        && accessor is { IsExtern: false, DeclaringSyntaxReferences: [var declaration] }
        && declaration.GetSyntax()
            is AccessorDeclarationSyntax
            {
                Body: null,
                ExpressionBody: null,
                SemicolonToken.RawKind: (int)SyntaxKind.SemicolonToken,
                AttributeLists.Count: 0
            };
}
