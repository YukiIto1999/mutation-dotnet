using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>LINQ to Objects のキー選択で値のメンバーを同じ型のキーへ取り違える変異の明示指定用の演算子</summary>
/// <remarks>
/// 対象は System.Linq.Enumerable の次のメソッドで明示した keySelector 引数だけ
/// 対象のメソッドは ToLookup・ToDictionary・GroupBy・OrderBy・OrderByDescending・ThenBy・ThenByDescending
/// 置き換えの対象は KeyValuePair 型の引数が持つ Value の直接のインスタンスフィールドかプロパティを返す式本体の lambda
/// 返すフィールドかプロパティの型が nullable 注釈まで Key と一致するときは本体を同じ引数の Key へ置き換え
/// </remarks>
public sealed class KeySelectorMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model) =>
        node
            is MemberAccessExpressionSyntax
            {
                RawKind: (int)SyntaxKind.SimpleMemberAccessExpression,
                Name: IdentifierNameSyntax,
                Expression: MemberAccessExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleMemberAccessExpression,
                    Expression: IdentifierNameSyntax,
                    Name: IdentifierNameSyntax { Identifier.ValueText: "Value" },
                } pair,
                Parent: LambdaExpressionSyntax
                {
                    Parent: ArgumentSyntax
                    {
                        Parent.Parent: InvocationExpressionSyntax invocation
                    } argument,
                } lambda,
            } selected
        && lambda.ExpressionBody == selected
        && KeepsTrivia(selected, pair)
        && KeySelectorBinding.SelectsValueMemberOfKeyType(
            selected,
            lambda,
            argument,
            invocation,
            model
        )
            ? [Swap(selected, pair)]
            : [];

    /// <summary>置換で消える区切りに空白以外の trivia がないことの判定</summary>
    /// <param name="selected">lambda の本体である Value のメンバーの参照</param>
    /// <param name="pair">本体の受け手である引数の Value の参照</param>
    /// <returns>コメントやディレクティブを失わない場合に真</returns>
    private static bool KeepsTrivia(
        MemberAccessExpressionSyntax selected,
        MemberAccessExpressionSyntax pair
    )
    {
        static bool Spacing(SyntaxTrivia trivia) =>
            trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
        return pair.Name.Identifier.TrailingTrivia.All(Spacing)
            && selected.OperatorToken.LeadingTrivia.All(Spacing)
            && selected.OperatorToken.TrailingTrivia.All(Spacing)
            && selected.Name.Identifier.LeadingTrivia.All(Spacing);
    }

    /// <summary>本体を同じ引数の Key の参照へ置き換える候補</summary>
    /// <param name="selected">lambda の本体である Value のメンバーの参照</param>
    /// <param name="pair">本体の受け手である引数の Value の参照</param>
    /// <returns>本体の前後の trivia を保った単体の式の置換</returns>
    private static MutationCandidate.ExpressionSwap Swap(
        MemberAccessExpressionSyntax selected,
        MemberAccessExpressionSyntax pair
    )
    {
        var key = SyntaxFactory
            .IdentifierName("Key")
            .WithLeadingTrivia(pair.Name.GetLeadingTrivia());
        var replacement = pair.WithName(key).WithTriviaFrom(selected);
        return new MutationCandidate.ExpressionSwap(
            selected,
            _ => replacement,
            nameof(KeySelectorMutator),
            replacement.WithoutTrivia().ToString(),
            MutationContexts.IsStaticContext(selected)
        );
    }
}
