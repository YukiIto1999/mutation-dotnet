using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>keySelector の lambda が Key と同じ型の Value のメンバーを変換なしで返すかどうかの束縛による判定</summary>
internal static class KeySelectorBinding
{
    /// <summary>keySelector を取る対象の Enumerable のメソッド名</summary>
    private static readonly HashSet<string> Methods = new(StringComparer.Ordinal)
    {
        "ToLookup",
        "ToDictionary",
        "GroupBy",
        "OrderBy",
        "OrderByDescending",
        "ThenBy",
        "ThenByDescending",
    };

    /// <summary>LINQ to Objects の keySelector が Key と同じ型の Value の直接のメンバーを変換なしで返すことの判定</summary>
    /// <param name="selected">lambda の本体である Value のメンバーの参照</param>
    /// <param name="lambda">keySelector として渡した lambda</param>
    /// <param name="argument">lambda を渡した引数</param>
    /// <param name="invocation">引数を含む呼び出し</param>
    /// <param name="model">呼び出しと lambda の束縛</param>
    /// <returns>Key への置換が同じ型の値の取り違えになる場合に真</returns>
    internal static bool SelectsValueMemberOfKeyType(
        MemberAccessExpressionSyntax selected,
        LambdaExpressionSyntax lambda,
        ArgumentSyntax argument,
        InvocationExpressionSyntax invocation,
        SemanticModel model
    )
    {
        if (
            PairParameter(lambda, argument, invocation, model) is not var (parameter, pairType)
            || model.GetOperation(selected)
                is not IMemberReferenceOperation
                {
                    Instance: IPropertyReferenceOperation
                    {
                        Property.Name: "Value",
                        Instance: IParameterReferenceOperation reference
                    } value,
                } member
            || !SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter)
            || !SymbolEqualityComparer.Default.Equals(value.Property.ContainingType, pairType)
            || !ReturnedUnconverted(member)
            || !DeclaredOn(value.Property.Type, member.Member.ContainingType)
            || pairType.GetMembers("Key") is not [IPropertySymbol key]
        )
        {
            return false;
        }

        return member switch
        {
            IPropertyReferenceOperation
            {
                Property: { IsStatic: false, IsIndexer: false, RefKind: RefKind.None } property
            } => SameKeyType(property.Type, key.Type),
            IFieldReferenceOperation
            {
                Field: { IsStatic: false, IsFixedSizeBuffer: false, RefKind: RefKind.None } field
            } => SameKeyType(field.Type, key.Type),
            _ => false,
        };
    }

    /// <summary>対象の Enumerable のメソッドへ keySelector として明示的に渡した lambda が持つ KeyValuePair 型の唯一の引数(該当しなければ不在)</summary>
    /// <param name="lambda">keySelector として渡した lambda</param>
    /// <param name="argument">lambda を渡した引数</param>
    /// <param name="invocation">引数を含む呼び出し</param>
    /// <param name="model">呼び出しと lambda の束縛</param>
    /// <returns>lambda の引数とその KeyValuePair 型</returns>
    private static (IParameterSymbol Parameter, INamedTypeSymbol PairType)? PairParameter(
        LambdaExpressionSyntax lambda,
        ArgumentSyntax argument,
        InvocationExpressionSyntax invocation,
        SemanticModel model
    )
    {
        var compilation = model.Compilation;
        if (
            model.GetOperation(invocation) is not IInvocationOperation call
            || !Methods.Contains(call.TargetMethod.Name)
            || !IsMetadataType(
                call.TargetMethod.ContainingType,
                compilation,
                "System.Linq.Enumerable"
            )
            || call.Arguments.FirstOrDefault(candidate => candidate.Syntax == argument)
                is not {
                    ArgumentKind: ArgumentKind.Explicit,
                    Parameter.Name: "keySelector",
                    Value: IDelegateCreationOperation
                    {
                        Target: IAnonymousFunctionOperation function
                    },
                }
            || function.Syntax != lambda
            || function.Symbol
                is not {
                    IsAsync: false,
                    Parameters: [
                        { RefKind: RefKind.None, Type: INamedTypeSymbol pairType } parameter,
                    ]
                }
            || !IsMetadataType(
                pairType.OriginalDefinition,
                compilation,
                "System.Collections.Generic.KeyValuePair`2"
            )
        )
        {
            return null;
        }

        return (parameter, pairType);
    }

    /// <summary>コンパイルが名前から一意に解決する参照 assembly 上の型との一致</summary>
    /// <param name="type">呼び出しか lambda から束縛した型の定義</param>
    /// <param name="compilation">対象ファイルを含むコンパイル</param>
    /// <param name="metadataName">期待する型の metadata 上の完全名</param>
    /// <returns>ソース上の同名の型や曖昧な同名の型でない場合に真</returns>
    private static bool IsMetadataType(
        INamedTypeSymbol type,
        Compilation compilation,
        string metadataName
    ) =>
        type.Locations.All(location => location.IsInMetadata)
        && SymbolEqualityComparer.Default.Equals(
            type,
            compilation.GetTypeByMetadataName(metadataName)
        );

    /// <summary>lambda の戻り値として暗黙の恒等変換だけを経る参照</summary>
    /// <param name="member">lambda の本体の操作</param>
    /// <returns>キャスト・ユーザー定義変換・dynamic・型の変わる暗黙変換を伴わない場合に真</returns>
    private static bool ReturnedUnconverted(IOperation member) =>
        member.Parent switch
        {
            IReturnOperation => true,
            IConversionOperation
            {
                IsImplicit: true,
                Conversion: { IsIdentity: true, IsUserDefined: false },
                Type.TypeKind: not TypeKind.Dynamic,
                Parent: IReturnOperation,
            } conversion => SymbolEqualityComparer.Default.Equals(conversion.Type, member.Type),
            _ => false,
        };

    /// <summary>Value の型自体か基底型かインターフェイスが宣言したメンバーかの判定</summary>
    /// <param name="type">Value の型</param>
    /// <param name="owner">参照したメンバーを宣言した型</param>
    /// <returns>拡張メンバーなど Value の外で宣言したメンバーでない場合に真</returns>
    private static bool DeclaredOn(ITypeSymbol type, INamedTypeSymbol owner) =>
        type switch
        {
            ITypeParameterSymbol parameter => parameter.ConstraintTypes.Any(constraint =>
                DeclaredOn(constraint, owner)
            ),
            _ => Lineage(type)
                .Concat(type.AllInterfaces)
                .Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, owner)),
        };

    /// <summary>型自体から最上位の基底型までの列</summary>
    /// <param name="type">起点の型</param>
    /// <returns>起点を先頭にした基底型の連鎖</returns>
    private static IEnumerable<ITypeSymbol> Lineage(ITypeSymbol type)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    /// <summary>選んだメンバーと Key が nullable 注釈まで含めて同じ型かの判定</summary>
    /// <param name="selectedType">Value のメンバーの型</param>
    /// <param name="keyType">lambda の引数の Key の型</param>
    /// <returns>置換で lambda の戻り値の型と nullable 状態が変わらない場合に真</returns>
    private static bool SameKeyType(ITypeSymbol selectedType, ITypeSymbol keyType) =>
        selectedType.TypeKind is not TypeKind.Dynamic
        && SymbolEqualityComparer.IncludeNullability.Equals(selectedType, keyType);
}
