using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Roslyn.Operators;

/// <summary>単独の文を実行しない場合の変異の生成</summary>
public sealed class StatementRemover : IMutationOperator
{
    /// <summary>除去後も文が必要な位置に置く空ブロック</summary>
    private static readonly BlockSyntax EmptyBlock = SyntaxFactory.Block();

    /// <inheritdoc />
    public IEnumerable<MutationCandidate> Candidates(SyntaxNode node, SemanticModel model)
    {
        if (node is not StatementSyntax statement || !IsRemovableStatement(statement, model))
        {
            yield break;
        }

        if (
            HasBindingImpact(statement)
            || (
                statement.ContainsDirectives
                && statement.DescendantTrivia(statement.Span).Any(trivia => trivia.IsDirective)
            )
        )
        {
            yield break;
        }

        var omit = statement.Parent is BlockSyntax or SwitchSectionSyntax;
        yield return new MutationCandidate.StatementSwap(
            statement,
            static _ => EmptyBlock,
            nameof(StatementRemover),
            omit ? "" : "{}",
            MutationContexts.IsStaticContext(statement)
        )
        {
            OmitFromSourceList = omit,
            Rephrase = () => Rephrasings.Omission(statement),
        };
    }

    /// <summary>元の文の種類に応じた除去の可否</summary>
    /// <param name="statement">元の構文木にある除去対象の文</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>対象となる種類の文で除去が成立する場合に真</returns>
    private static bool IsRemovableStatement(StatementSyntax statement, SemanticModel model) =>
        statement switch
        {
            ExpressionStatementSyntax expression => IsRemovable(expression.Expression, model),
            BreakStatementSyntax => ExitsLoop(statement) && CanContinueWithout(statement, model),
            ContinueStatementSyntax or ReturnStatementSyntax { Expression: null } =>
                JumpContinuation.HasContinuation(statement, model)
                    && CanContinueWithout(statement, model),
            ThrowStatementSyntax => CanContinueWithout(statement, model),
            YieldStatementSyntax yieldStatement => KeepsIteratorWithWork(yieldStatement, model)
                && CanContinueWithout(statement, model),
            _ => false,
        };

    /// <summary>最も内側の脱出先がループである break の選別</summary>
    /// <param name="statement">除去対象の break 文</param>
    /// <returns>switch ではなくループを抜ける場合に真</returns>
    private static bool ExitsLoop(StatementSyntax statement) =>
        statement
            .Ancestors()
            .FirstOrDefault(node =>
                node
                    is SwitchStatementSyntax
                        or ForStatementSyntax
                        or CommonForEachStatementSyntax
                        or WhileStatementSyntax
                        or DoStatementSyntax
            )
            is not (null or SwitchStatementSyntax);

    /// <summary>到達可能なジャンプを落としても元の位置で束縛が成立するかの判定</summary>
    /// <param name="statement">元の構文木上のジャンプ文</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>ジャンプに到達できて除去後もコンパイル可能な場合に真</returns>
    private static bool CanContinueWithout(StatementSyntax statement, SemanticModel model) =>
        model.AnalyzeControlFlow(statement) is { Succeeded: true, StartPointIsReachable: true }
        && InPlaceBinding.IsValid(model, statement, EmptyBlock);

    /// <summary>同じ iterator を維持する意味のある yield 除去の選別</summary>
    /// <param name="statement">除去対象の yield 文</param>
    /// <param name="model">元の構文木の意味解析</param>
    /// <returns>別の yield が残り除去で iterator の実行が変わり得る場合に真</returns>
    private static bool KeepsIteratorWithWork(YieldStatementSyntax statement, SemanticModel model)
    {
        var body = statement
            .Ancestors()
            .OfType<BlockSyntax>()
            .FirstOrDefault(block =>
                block.Parent
                    is BaseMethodDeclarationSyntax
                        or AccessorDeclarationSyntax
                        or LocalFunctionStatementSyntax
            );
        return body is not null
            && (
                statement.IsKind(SyntaxKind.YieldReturnStatement)
                || JumpContinuation.HasContinuation(statement, model)
            )
            && body.DescendantNodes(static node =>
                    node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
                )
                .Any(node => node is YieldStatementSyntax && node != statement);
    }

    /// <summary>取り除いても compile が成立する文の式かの判定</summary>
    private static bool IsRemovable(ExpressionSyntax expression, SemanticModel model) =>
        expression switch
        {
            InvocationExpressionSyntax => true,
            AwaitExpressionSyntax awaited => awaited.Expression is InvocationExpressionSyntax,
            AssignmentExpressionSyntax assignment => TargetStaysAssigned(assignment.Left, model),
            PrefixUnaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.PreIncrementExpression
                    or (int)SyntaxKind.PreDecrementExpression
            } prefix => TargetStaysAssigned(prefix.Operand, model),
            PostfixUnaryExpressionSyntax postfix => TargetStaysAssigned(postfix.Operand, model),
            _ => false,
        };

    /// <summary>代入先が除去後も確実代入を保つかの判定</summary>
    private static bool TargetStaysAssigned(ExpressionSyntax target, SemanticModel model) =>
        model.GetSymbolInfo(target).Symbol switch
        {
            IFieldSymbol => true,
            IPropertySymbol => true,
            IParameterSymbol parameter => parameter.RefKind != RefKind.Out,
            ILocalSymbol { IsRef: false } local => HasInitializer(local),
            _ => false,
        };

    /// <summary>宣言時に初期化子を持つ local かの判定</summary>
    private static bool HasInitializer(ILocalSymbol local) =>
        local
            .DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
            .OfType<VariableDeclaratorSyntax>()
            .Any(declarator => declarator.Initializer is not null);

    /// <summary>out 変数宣言など、除去が束縛へ波及する文かの判定</summary>
    private static bool HasBindingImpact(StatementSyntax statement) =>
        statement
            .DescendantNodes()
            .Any(n =>
                n is DeclarationExpressionSyntax
                || (
                    n is ArgumentSyntax argument
                    && argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)
                )
            );
}
