using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>手で組んだ置換と再解析したソースの構文、トークン、コンパイラ指示の照合</summary>
internal static class SourceSyntax
{
    internal static bool Matches(SyntaxNodeOrToken left, SyntaxNodeOrToken right)
    {
        if (left.IsIncrementallyIdenticalTo(right))
        {
            return true;
        }
        if (
            left.RawKind != right.RawKind
            || left.IsNode != right.IsNode
            || left.IsMissing != right.IsMissing
        )
        {
            return false;
        }
        if (left.IsToken)
        {
            var a = left.AsToken();
            var b = right.AsToken();
            return a.Text == b.Text
                && SameDirectives(a.LeadingTrivia, b.LeadingTrivia)
                && SameDirectives(a.TrailingTrivia, b.TrailingTrivia);
        }

        var first = left.ChildNodesAndTokens();
        var second = right.ChildNodesAndTokens();
        if (first.Count != second.Count)
        {
            return false;
        }
        var others = second.GetEnumerator();
        foreach (var child in first)
        {
            others.MoveNext();
            if (!Matches(child, others.Current))
            {
                return false;
            }
        }
        return true;
    }

    private static bool SameDirectives(SyntaxTriviaList left, SyntaxTriviaList right)
    {
        var first = left.GetEnumerator();
        var second = right.GetEnumerator();
        while (NextDirective(ref first))
        {
            if (
                !NextDirective(ref second)
                || first.Current.RawKind != second.Current.RawKind
                || first.Current.ToFullString() != second.Current.ToFullString()
            )
            {
                return false;
            }
        }
        return !NextDirective(ref second);
    }

    private static bool NextDirective(ref SyntaxTriviaList.Enumerator trivia)
    {
        while (trivia.MoveNext())
        {
            if (
                trivia.Current.IsDirective
                || trivia.Current.IsKind(SyntaxKind.SkippedTokensTrivia)
                || trivia.Current.IsKind(SyntaxKind.DisabledTextTrivia)
            )
            {
                return true;
            }
        }
        return false;
    }
}
