using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>新規オブジェクトへの同名メンバーの転記漏れを検査する演算子</summary>
public sealed class CopyOmissionMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node
            is BaseObjectCreationExpressionSyntax
            {
                Initializer:
                {
                    RawKind: (int)SyntaxKind.ObjectInitializerExpression,
                    Expressions.Count: >= 2,
                    ContainsDirectives: false
                } initializer
            } creation
        && model.GetOperation(creation) is IObjectCreationOperation
            ? Omissions(creation, initializer, model)
            : [];

    /// <summary>同じ変数から異なるメンバーを転記する箇所ごとの単体変異</summary>
    /// <param name="creation">書き換えるオブジェクト生成式</param>
    /// <param name="initializer">転記先の初期化子</param>
    /// <param name="model">転記元の変数を識別する意味解析</param>
    /// <returns>必須メンバーを残す省略候補の列</returns>
    private static IEnumerable<MutationCandidate> Omissions(
        BaseObjectCreationExpressionSyntax creation,
        InitializerExpressionSyntax initializer,
        SemanticModel model
    )
    {
        var inStaticContext = MutationContexts.IsStaticContext(creation);
        var sourceOnly =
            creation is ImplicitObjectCreationExpressionSyntax
            && creation.Parent
                is not ArrowExpressionClauseSyntax
                {
                    Parent: MethodDeclarationSyntax
                        or LocalFunctionStatementSyntax
                        or PropertyDeclarationSyntax
                }
                ? "target-typed-construction"
                : null;
        var groups = Copies(initializer, model)
            .GroupBy(copy => copy.Receiver, SymbolEqualityComparer.Default);
        foreach (var group in groups)
        {
            var first = group.First().Destination;
            if (!group.Any(copy => !SymbolEqualityComparer.Default.Equals(copy.Destination, first)))
            {
                continue;
            }

            foreach (var (index, _, destination) in group)
            {
                if (
                    destination
                        is not (
                            IPropertySymbol { IsRequired: true }
                            or IFieldSymbol { IsRequired: true }
                        )
                    && CanRemove(initializer.Expressions, index)
                )
                {
                    yield return new MutationCandidate.ExpressionSwap(
                        creation,
                        visited => WithoutCopy((BaseObjectCreationExpressionSyntax)visited, index),
                        nameof(CopyOmissionMutator),
                        "",
                        inStaticContext
                    )
                    {
                        ReportTarget = initializer.Expressions[index],
                        SourceOnlyReason = sourceOnly,
                    };
                }
            }
        }
    }

    /// <summary>変換を挟まず同名の格納先へ直接転記する初期化子の要素</summary>
    /// <param name="initializer">転記を探すオブジェクト初期化子</param>
    /// <param name="model">左右のメンバーを識別する意味解析</param>
    /// <returns>各転記の位置と転記元の変数と転記先のメンバー</returns>
    private static IEnumerable<(int Index, ISymbol Receiver, ISymbol Destination)> Copies(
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

    /// <summary>省略する代入と区切りに残すべき注釈がないことの判定</summary>
    /// <param name="expressions">転記先の初期化子の要素列</param>
    /// <param name="index">省略する要素の位置</param>
    /// <returns>空白以外の trivia を失わない場合に真</returns>
    private static bool CanRemove(SeparatedSyntaxList<ExpressionSyntax> expressions, int index)
    {
        static bool Spacing(SyntaxTrivia trivia) =>
            trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
        if (!expressions[index].DescendantTrivia().All(Spacing))
        {
            return false;
        }

        if (index >= expressions.SeparatorCount)
        {
            return true;
        }

        var separator = expressions.GetSeparator(index);
        return separator.LeadingTrivia.All(Spacing) && separator.TrailingTrivia.All(Spacing);
    }

    /// <summary>指定した転記だけを後続のカンマとともに除いたオブジェクト生成式</summary>
    /// <param name="creation">子孫の書き換えを保持する生成式</param>
    /// <param name="index">除く転記の位置</param>
    /// <returns>構築方法と残りの初期化を保持した生成式</returns>
    private static BaseObjectCreationExpressionSyntax WithoutCopy(
        BaseObjectCreationExpressionSyntax creation,
        int index
    )
    {
        var initializer = creation.Initializer!;
        var entries = initializer.Expressions.GetWithSeparators().RemoveAt(index * 2);
        if (index < initializer.Expressions.SeparatorCount)
        {
            entries = entries.RemoveAt(index * 2);
            var leading = initializer.Expressions[index].GetLeadingTrivia();
            if (
                leading.Count > 0
                && index < initializer.Expressions.Count - 1
                && !initializer
                    .Expressions.GetSeparator(index)
                    .TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia)
            )
            {
                var next = entries[index * 2].AsNode()!;
                entries = entries.Replace(
                    next,
                    next.WithLeadingTrivia(leading.AddRange(next.GetLeadingTrivia()))
                );
            }
        }

        return creation.WithInitializer(
            initializer.WithExpressions(SyntaxFactory.SeparatedList<ExpressionSyntax>(entries))
        );
    }
}
