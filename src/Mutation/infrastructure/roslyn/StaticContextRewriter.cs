using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>static 初期化の実行区間を切替クラスへ通知する計装の織り込み</summary>
/// <remarks>
/// 一つでも計装から漏れた初期化は、変異への到達を、たまたま最初に型へ触れたテストだけの到達として記録し、残りのテストを走らせずに生存と判定させる。
/// 包み方は宣言の形だけで決め、包めないものを黙って外す分岐を持たない。包んだ結果がコンパイルできなければ、対象の変異は全て単体のソースで判定される
/// </remarks>
public static class StaticContextRewriter
{
    /// <summary>using の別名と名前空間によらず同じ型を指す書き方</summary>
    private static readonly SymbolDisplayFormat Spelled =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
        );

    private static readonly TypeSyntax Address = ParseTypeName("global::System.IntPtr");

    private static readonly ExpressionSyntax SwitchClass = ParseExpression(
        $"global::{MutantSwitchSource.Namespace}.{MutantSwitchSource.ClassName}"
    );

    /// <summary>static 初期化で実行される本体と初期化子を包む計装の追加</summary>
    /// <param name="root">変異を織り込んだ後の構文木の根。変異させない文書では元の根</param>
    /// <param name="original">変異を織り込む前の文書の意味解析</param>
    /// <returns>計装を足した根。対象がなければ元のまま</returns>
    public static SyntaxNode Rewrite(SyntaxNode root, SemanticModel original)
    {
        var members = Members(root)
            .Select((member, index) => (member, index))
            .Where(entry => RunsDuringInitialization(entry.member))
            .ToDictionary(entry => entry.member, entry => entry.index);
        if (members.Count == 0)
        {
            return root;
        }

        // 織り込みは宣言を増減しないので、元の文書の同じ宣言を順番で引ける
        var declarations = Members(original.SyntaxTree.GetRoot()).ToArray();
        return root.ReplaceNodes(
            members.Keys,
            (member, _) => Tracked(member, declarations[members[member]], original)
        );
    }

    /// <summary>文書の順に並べた、型とその member の宣言</summary>
    private static IEnumerable<SyntaxNode> Members(SyntaxNode root) =>
        root.DescendantNodes(node =>
                node
                    is CompilationUnitSyntax
                        or BaseNamespaceDeclarationSyntax
                        or TypeDeclarationSyntax
            )
            .OfType<MemberDeclarationSyntax>();

    /// <summary>static 初期化の間に実行するコードを持つ member かの判定</summary>
    private static bool RunsDuringInitialization(SyntaxNode node) =>
        node switch
        {
            ConstructorDeclarationSyntax constructor => constructor.Modifiers.Any(
                SyntaxKind.StaticKeyword
            ) && HasBody(constructor),
            MethodDeclarationSyntax method => IsModuleInitializer(method) && HasBody(method),
            BaseFieldDeclarationSyntax field => field.Modifiers.Any(SyntaxKind.StaticKeyword)
                && field.Declaration.Variables.Any(variable =>
                    Computes(variable.Initializer, field.Declaration.Type)
                ),
            PropertyDeclarationSyntax property => property.Modifiers.Any(SyntaxKind.StaticKeyword)
                && Computes(property.Initializer, property.Type),
            _ => false,
        };

    private static bool HasBody(BaseMethodDeclarationSyntax method) =>
        method.Body is not null || method.ExpressionBody is not null;

    private static bool IsModuleInitializer(MethodDeclarationSyntax method) =>
        method.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword }
        && method
            .AttributeLists.SelectMany(list => list.Attributes)
            .Any(attribute =>
                attribute.Name.GetLastToken().ValueText
                    is "ModuleInitializer"
                        or "ModuleInitializerAttribute"
            );

    /// <summary>評価にコードの実行を伴いうる初期化子か。組み込みの型の定数は変異に届かず、包めば元に無い型初期化子を生むだけになる</summary>
    /// <remarks>ほかの型では、定数からの変換が利用者の定めた演算子のことがある</remarks>
    private static bool Computes(EqualsValueClauseSyntax? initializer, TypeSyntax declared) =>
        initializer is not null
        && !(
            initializer.Value is LiteralExpressionSyntax
            && NotNull(declared) is PredefinedTypeSyntax
        );

    private static TypeSyntax NotNull(TypeSyntax type) =>
        type is NullableTypeSyntax nullable ? nullable.ElementType : type;

    private static SyntaxNode Tracked(
        SyntaxNode member,
        SyntaxNode declaration,
        SemanticModel original
    ) =>
        member switch
        {
            BaseMethodDeclarationSyntax method => method
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(Guarded(method)),
            PropertyDeclarationSyntax property => property.WithInitializer(
                Enclosed(
                    property.Initializer!,
                    property.Type,
                    () => ArrayAt(((PropertyDeclarationSyntax)declaration).Type, original)
                )
            ),
            BaseFieldDeclarationSyntax field => field.WithDeclaration(
                field.Declaration.ReplaceNodes(
                    field
                        .Declaration.Variables.Select(variable => variable.Initializer)
                        .OfType<EqualsValueClauseSyntax>()
                        .Where(initializer => Computes(initializer, field.Declaration.Type)),
                    (_, initializer) =>
                        Enclosed(
                            initializer,
                            field.Declaration.Type,
                            () =>
                                ArrayAt(
                                    ((BaseFieldDeclarationSyntax)declaration).Declaration.Type,
                                    original
                                )
                        )
                )
            ),
            _ => member,
        };

    /// <summary>宣言に書かれた配列の型。別名で書かれていれば、別名の指す配列の型を書き下す</summary>
    private static ArrayTypeSyntax ArrayAt(TypeSyntax declared, SemanticModel original) =>
        NotNull(declared) as ArrayTypeSyntax
        ?? (ArrayTypeSyntax)ParseTypeName(
            original.GetTypeInfo(NotNull(declared)).Type!.ToDisplayString(Spelled)
        );

    /// <summary>本体の EnterStatic / ExitStatic での包み込み</summary>
    private static BlockSyntax Guarded(BaseMethodDeclarationSyntax method)
    {
        var body =
            method.Body
            ?? Block(
                method.ExpressionBody!.Expression is ThrowExpressionSyntax thrown
                    ? ThrowStatement(thrown.Expression)
                    : ExpressionStatement(method.ExpressionBody.Expression)
            );
        return Block(
            ParseStatement($"global::{MutantSwitchSource.EnterStaticInvocation}();"),
            TryStatement(
                Block(body.Statements),
                default,
                FinallyClause(
                    Block(ParseStatement($"global::{MutantSwitchSource.ExitStaticInvocation}();"))
                )
            )
        );
    }

    /// <summary>値を static 初期化の中で評価したまま、評価の間だけ初期化文脈に入る初期化子</summary>
    /// <param name="initializer">宣言の初期化子</param>
    /// <param name="declared">宣言に書かれた型。値を包む前と同じ変換を値へ掛ける</param>
    /// <param name="array">宣言でしか書けない `{ … }` の配列初期化子が作る配列の型</param>
    /// <returns>値を `CloseStatic&lt;T&gt;(OpenStatic(), 値)` の第二引数へ移した初期化子</returns>
    /// <remarks>
    /// 引数は左から評価されるので、値の評価の間だけ初期化文脈に入る。値を delegate に移さないので、初期化中の reflection が見る呼び出し元も元の初期化のままになる。
    /// 値の評価が例外で終われば文脈を出ないので、以後のその thread の hit は static とみなす
    /// </remarks>
    private static EqualsValueClauseSyntax Enclosed(
        EqualsValueClauseSyntax initializer,
        TypeSyntax declared,
        Func<ArrayTypeSyntax> array
    )
    {
        var type = declared.WithoutTrivia();
        var value = initializer.Value is InitializerExpressionSyntax elements
            ? ArrayCreationExpression(
                Token(SyntaxKind.NewKeyword).WithTrailingTrivia(Space),
                array(),
                elements
            )
            : initializer.Value.WithoutTrivia();
        ExpressionSyntax tracked = type is PointerTypeSyntax or FunctionPointerTypeSyntax
            ? CastExpression(
                type,
                Evaluated(
                    Address,
                    CastExpression(Address, CastExpression(type, ParenthesizedExpression(value)))
                )
            )
            : Evaluated(type, value);
        return initializer.WithValue(tracked.WithTriviaFrom(initializer.Value));
    }

    private static InvocationExpressionSyntax Evaluated(TypeSyntax type, ExpressionSyntax value) =>
        InvocationExpression(
            MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                SwitchClass,
                GenericName(MutantSwitchSource.CloseStaticMethod).AddTypeArgumentListArguments(type)
            ),
            ArgumentList(
                SeparatedList([
                    Argument(
                        ParseExpression($"global::{MutantSwitchSource.OpenStaticInvocation}()")
                    ),
                    Argument(value),
                ])
            )
        );
}
