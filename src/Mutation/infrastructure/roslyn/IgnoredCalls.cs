using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>変異させない method の呼び出しに属する候補の判定</summary>
/// <remarks>
/// 属するのは呼び出しそのものと引数
/// 受信側は別の処理なので対象外
/// </remarks>
internal static class IgnoredCalls
{
    /// <summary>報告範囲が無視指定の method の呼び出しかその引数の中かの判定</summary>
    /// <param name="reported">候補の報告範囲</param>
    /// <param name="policy">無視する method 名を持つ選別方針</param>
    /// <returns>属するなら真</returns>
    public static bool Contain(SyntaxNode reported, MutationPolicy policy) =>
        policy.HasIgnoredMethods && (IsCall(reported, policy) || IsArgument(reported, policy));

    /// <summary>無視指定の呼び出しの引数の中かの判定</summary>
    private static bool IsArgument(SyntaxNode reported, MutationPolicy policy) =>
        reported
            .AncestorsAndSelf()
            .OfType<ArgumentListSyntax>()
            .Any(list => list.Parent is InvocationExpressionSyntax call && IsIgnored(call, policy));

    /// <summary>無視指定の呼び出しそのものかの判定</summary>
    /// <remarks>
    /// <c>await</c> する連なりの末尾で多いのは先の呼び出しが始めた処理の待ち方だけを変える場合
    /// 属するとみなすのは連なりの全ての呼び出しが無視指定のときだけ
    /// </remarks>
    private static bool IsCall(SyntaxNode node, MutationPolicy policy) =>
        node switch
        {
            ExpressionStatementSyntax statement => IsCall(statement.Expression, policy),
            ParenthesizedExpressionSyntax wrapped => IsCall(wrapped.Expression, policy),
            ConditionalAccessExpressionSyntax access => IsCall(access.WhenNotNull, policy),
            AwaitExpressionSyntax awaited => Chain(awaited.Expression) is { Length: > 0 } calls
                && calls.All(call => IsIgnored(call, policy)),
            InvocationExpressionSyntax call => IsIgnored(call, policy),
            SimpleNameSyntax
            {
                Parent: MemberAccessExpressionSyntax
                {
                    Parent: InvocationExpressionSyntax call
                } access
            } name when access.Name == name => IsCall(call, policy),
            SimpleNameSyntax
            {
                Parent: MemberBindingExpressionSyntax { Parent: InvocationExpressionSyntax call }
            } => IsCall(call, policy),
            _ => false,
        };

    /// <summary>式が行う呼び出しの列挙(引数の中を除外)</summary>
    private static InvocationExpressionSyntax[] Chain(ExpressionSyntax expression) =>
        [
            .. expression
                .DescendantNodesAndSelf(node => node is not ArgumentListSyntax)
                .OfType<InvocationExpressionSyntax>(),
        ];

    /// <summary>呼び出し先が単純名を持ちその名前が無視対象かの判定</summary>
    private static bool IsIgnored(InvocationExpressionSyntax invocation, MutationPolicy policy) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => policy.IgnoresMethod(
                member.Name.Identifier.ValueText
            ),
            MemberBindingExpressionSyntax binding => policy.IgnoresMethod(
                binding.Name.Identifier.ValueText
            ),
            SimpleNameSyntax name => policy.IgnoresMethod(name.Identifier.ValueText),
            _ => false,
        };
}
