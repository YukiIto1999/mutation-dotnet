using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Tests;

/// <summary>候補の変換を元の構文木へ一件だけ当てた変異後のソース</summary>
public static class CandidatePatch
{
    /// <summary>schemata と同じ変換を元の位置へ当てた構文木の根</summary>
    /// <param name="candidate">当てる候補</param>
    /// <returns>変異後の構文木の根</returns>
    public static SyntaxNode Apply(MutationCandidate candidate)
    {
        var root = candidate.Target.SyntaxTree.GetRoot();
        return candidate switch
        {
            MutationCandidate.ExpressionSwap swap => root.ReplaceNode(
                swap.Expression,
                swap.Apply(swap.Expression)
            ),
            MutationCandidate.StatementSwap swap => root.ReplaceNode(
                swap.Statement,
                swap.Apply(swap.Statement)
            ),
            _ => throw new ArgumentException("式か文の候補が必要", nameof(candidate)),
        };
    }

    /// <summary>変異後のソースの全文</summary>
    /// <param name="candidate">当てる候補</param>
    /// <returns>trivia を含む変異後のソース</returns>
    public static string Source(MutationCandidate candidate) => Apply(candidate).ToFullString();

    /// <summary>変異後のソースを再解析しても同じ構文木になるか</summary>
    /// <param name="candidate">当てる候補</param>
    /// <returns>文字列化で結合が変わらなければ真</returns>
    public static bool ReparsesIdentically(MutationCandidate candidate)
    {
        var patched = Apply(candidate);
        var reparsed = CSharpSyntaxTree.ParseText(patched.ToFullString()).GetRoot();
        return SyntaxFactory.AreEquivalent(reparsed, patched, topLevel: false);
    }
}
