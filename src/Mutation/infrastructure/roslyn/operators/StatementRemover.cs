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
                HasContinuation(statement, model) && CanContinueWithout(statement, model),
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
                || HasContinuation(statement, model)
            )
            && body.DescendantNodes(static node =>
                    node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
                )
                .Any(node => node is YieldStatementSyntax && node != statement);
    }

    /// <summary>ジャンプを除いた後に、ジャンプ先と異なる継続へ進むかの判定</summary>
    /// <remarks>構造上そのままジャンプ先へ抜ける末尾のジャンプと、同じ脱出が続くジャンプは等価として除外</remarks>
    /// <param name="statement">除去対象の値なしの return、continue、yield break 文</param>
    /// <param name="model">一定値の条件を判定する意味解析</param>
    /// <returns>次に実行する文かループの繰り返しを確認できる場合に真</returns>
    private static bool HasContinuation(StatementSyntax statement, SemanticModel model)
    {
        var target = JumpTarget(statement);
        for (
            SyntaxNode child = statement;
            child.Parent is { } parent && parent != target;
            child = parent
        )
        {
            if (
                child is StatementSyntax current
                && NextStatement(parent, current, model) is { } next
            )
            {
                return next
                        is not (
                            BreakStatementSyntax
                            or ContinueStatementSyntax
                            or GotoStatementSyntax
                        )
                    && next.RawKind != statement.RawKind;
            }

            if (
                parent is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax
                || (
                    parent is DoStatementSyntax loop
                    && model.GetConstantValue(loop.Condition)
                        is not { HasValue: true, Value: false }
                )
            )
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>ジャンプが制御を移す先の構文 node</summary>
    /// <param name="statement">除去対象のジャンプ文</param>
    /// <returns>continue なら最も内側のループ、それ以外は最も内側の関数本体の持ち主か最上位ステートメントの文書</returns>
    private static SyntaxNode? JumpTarget(StatementSyntax statement) =>
        statement is ContinueStatementSyntax
            ? statement
                .Ancestors()
                .FirstOrDefault(static node =>
                    node
                        is ForStatementSyntax
                            or CommonForEachStatementSyntax
                            or WhileStatementSyntax
                            or DoStatementSyntax
                )
            : statement
                .Ancestors()
                .FirstOrDefault(static node =>
                    node
                        is BaseMethodDeclarationSyntax
                            or AccessorDeclarationSyntax
                            or LocalFunctionStatementSyntax
                            or AnonymousFunctionExpressionSyntax
                            or CompilationUnitSyntax
                );

    /// <summary>同じ文の列で後に続く、実行し得る最初の文</summary>
    /// <param name="parent">文の列を持つ block、switch の節、最上位ステートメント</param>
    /// <param name="current">列の中の現在の文</param>
    /// <param name="model">条件分岐の一定値を判定する意味解析</param>
    /// <returns>実行し得る後続の文があればその文</returns>
    private static StatementSyntax? NextStatement(
        SyntaxNode parent,
        StatementSyntax current,
        SemanticModel model
    ) =>
        parent switch
        {
            BlockSyntax block => NextExecutableStatement(
                block.Statements,
                block.Statements.IndexOf(current) + 1,
                model
            ),
            SwitchSectionSyntax section => NextExecutableStatement(
                section.Statements,
                section.Statements.IndexOf(current) + 1,
                model
            ),
            GlobalStatementSyntax { Parent: CompilationUnitSyntax unit } global => unit
                .Members.SkipWhile(member => member != global)
                .Skip(1)
                .OfType<GlobalStatementSyntax>()
                .Select(next => FirstExecutableStatement(next.Statement, model))
                .FirstOrDefault(next => next is not null),
            _ => null,
        };

    /// <summary>作用のない文を飛ばした後の字句上の継続先</summary>
    /// <param name="statements">継続先を探す文の列</param>
    /// <param name="start">探索開始位置</param>
    /// <param name="model">条件分岐の一定値を判定する意味解析</param>
    /// <returns>実行し得る最初の文があればその文</returns>
    private static StatementSyntax? NextExecutableStatement(
        SyntaxList<StatementSyntax> statements,
        int start,
        SemanticModel model
    )
    {
        for (var index = start; index < statements.Count; index++)
        {
            if (FirstExecutableStatement(statements[index], model) is { } next)
            {
                return next;
            }
        }
        return null;
    }

    /// <summary>実行が確定した内側の文へ展開した場合の最初の作用</summary>
    /// <param name="statement">継続先になる可能性のある文</param>
    /// <param name="model">条件分岐の一定値を判定する意味解析</param>
    /// <returns>実行し得る文がなければ不在</returns>
    private static StatementSyntax? FirstExecutableStatement(
        StatementSyntax? statement,
        SemanticModel model
    ) =>
        statement switch
        {
            null or EmptyStatementSyntax or LocalFunctionStatementSyntax => null,
            BlockSyntax block => NextExecutableStatement(block.Statements, 0, model),
            IfStatementSyntax conditional
                when model.GetConstantValue(conditional.Condition)
                    is { HasValue: true, Value: bool condition } => FirstExecutableStatement(
                condition ? conditional.Statement : conditional.Else?.Statement,
                model
            ),
            _ => statement,
        };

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
