using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>Regex の pattern 引数の文字列リテラルを構成要素ごとに書き換えた正規表現へ置き換える変異の生成</summary>
/// <remarks>
/// 対象は System.Text.RegularExpressions.Regex の constructor と static method の pattern 引数に直接書いた文字列リテラルだけ
/// 定数・補間文字列・GeneratedRegex 属性・利用者の method へ渡す pattern は対象外
/// 定数でない RegexOptions と IgnorePatternWhitespace も対象外
/// </remarks>
public sealed class RegexMutator : IMutationOperator
{
    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (
            node is not LiteralExpressionSyntax literal
            || !literal.IsKind(SyntaxKind.StringLiteralExpression)
            || literal.Parent
                is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: { } call } } argument
            || call is not (BaseObjectCreationExpressionSyntax or InvocationExpressionSyntax)
            || PatternOptions(call, argument, model) is not { } options
        )
        {
            return [];
        }

        var inStatic = MutationContexts.IsStaticContext(literal);
        return RegexPatternMutations
            .Mutate(literal.Token.ValueText, options)
            .Select(pattern =>
            {
                var replacement = SyntaxFactory
                    .LiteralExpression(
                        SyntaxKind.StringLiteralExpression,
                        SyntaxFactory.Literal(pattern)
                    )
                    .WithTriviaFrom(literal);
                return (MutationCandidate)
                    new MutationCandidate.ExpressionSwap(
                        literal,
                        _ => replacement,
                        nameof(RegexMutator),
                        replacement.ToString(),
                        inStatic
                    );
            });
    }

    /// <summary>引数が Regex の pattern 引数なら同じ呼び出しの RegexOptions</summary>
    /// <returns>pattern 引数でないか option が定数でないか空白を無視する指定なら不在</returns>
    private static RegexOptions? PatternOptions(
        SyntaxNode call,
        ArgumentSyntax argument,
        SemanticModel model
    )
    {
        var arguments = model.GetOperation(call) switch
        {
            IObjectCreationOperation creation when IsRegex(creation.Constructor?.ContainingType) =>
                creation.Arguments,
            IInvocationOperation invocation
                when invocation.TargetMethod.IsStatic
                    && IsRegex(invocation.TargetMethod.ContainingType) => invocation.Arguments,
            _ => [],
        };
        var isPattern = arguments.Any(candidate =>
            candidate.Syntax == argument
            && candidate.Parameter
                is { Name: "pattern", Type.SpecialType: SpecialType.System_String }
        );
        if (!isPattern)
        {
            return null;
        }

        var options = arguments.FirstOrDefault(candidate => candidate.Parameter?.Name == "options");
        if (options is null)
        {
            return RegexOptions.None;
        }

        return
            options.Value.ConstantValue is { HasValue: true, Value: int value }
            && ((RegexOptions)value & RegexOptions.IgnorePatternWhitespace) == 0
            ? (RegexOptions)value
            : null;
    }

    /// <summary>System.Text.RegularExpressions.Regex かの判定</summary>
    private static bool IsRegex(INamedTypeSymbol? type) =>
        type
            is {
                Name: "Regex",
                ContainingNamespace:
                {
                    Name: "RegularExpressions",
                    ContainingNamespace:
                    {
                        Name: "Text",
                        ContainingNamespace:
                        { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                    }
                }
            }
        && type.Locations.Any(location => location.IsInMetadata);
}

/// <summary>正規表現の pattern の変異の列挙と Regex の構築による検査</summary>
internal static class RegexPatternMutations
{
    /// <summary>元の pattern が構築できて扱える構文だけからなるときの構築できる書き換えの列</summary>
    /// <param name="pattern">元の pattern</param>
    /// <param name="options">pattern と共に Regex へ渡す option</param>
    /// <returns>重複と元と同じものを除いて文書順に並べた書き換えの列(扱えなければ空)</returns>
    internal static IEnumerable<string> Mutate(string pattern, RegexOptions options)
    {
        if (
            (options & (RegexOptions.IgnorePatternWhitespace | RegexOptions.ECMAScript)) != 0
            || !Constructs(pattern, options)
            || RegexPatternScanner.Variants(pattern, (options & RegexOptions.ExplicitCapture) == 0)
                is not { } variants
        )
        {
            return [];
        }

        return variants
            .Where(variant => !string.Equals(variant, pattern, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Where(variant => Constructs(variant, options));
    }

    /// <summary>
    /// pattern と option で Regex を構築できるかの判定
    /// 照合はせずコンパイル済み化の指定を外しての判定
    /// </summary>
    private static bool Constructs(string pattern, RegexOptions options)
    {
        try
        {
            _ = new Regex(pattern, options & ~RegexOptions.Compiled, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }
}
