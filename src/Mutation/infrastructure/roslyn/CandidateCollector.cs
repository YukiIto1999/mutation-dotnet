using Mutation.Domain;
using Mutation.Infrastructure.Roslyn.Operators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;


namespace Mutation.Infrastructure.Roslyn;

/// <summary>一ファイルの構文木からの変異候補の収集</summary>
public static class CandidateCollector
{
    /// <summary>既定の演算子一式</summary>
    public static IReadOnlyList<IMutationOperator> DefaultOperators { get; } =
        [
            new BinaryOperatorMutator(),
            new RelationalPatternMutator(),
            new BinaryPatternMutator(),
            new IsPatternNegationMutator(),
            new AssignmentMutator(),
            new UnaryMutator(),
            new CheckedMutator(),
            new LiteralMutator(),
            new RegexMutator(),
            new ConditionMutator(),
            new LinqMethodMutator(),
            new StringMethodMutator(),
            new MathMethodMutator(),
            new InitializerMutator(),
            new NullCoalesceMutator(),
            new StatementRemover(),
            new MethodBodyNullifier(),
        ];

    /// <summary>明示指定で利用できる演算子の全件</summary>
    internal static IReadOnlyList<IMutationOperator> AvailableOperators { get; } =
        [.. DefaultOperators, new CopyOmissionMutator(), new KeySelectorMutator(), new CancellationForwardingMutator()];

    /// <summary>指定した名前に対応する演算子の登録順の列挙</summary>
    /// <param name="names">明示した演算子の名前の列</param>
    /// <returns>選ばれた演算子の集合または未指定時の既定の集合</returns>
    internal static IReadOnlyList<IMutationOperator> OperatorsFor(IReadOnlyList<string>? names) =>
        names is null
            ? DefaultOperators
            : AvailableOperators.Where(op => names.Contains(op.Name, StringComparer.OrdinalIgnoreCase)).ToArray();

    /// <summary>構文木を一度走査して、選別方針が許す候補を文書順で列挙</summary>
    /// <param name="root">対象ファイルの構文木の根</param>
    /// <param name="model">対象ファイルの意味解析</param>
    /// <param name="operators">適用する演算子の列</param>
    /// <param name="policy">演算子と呼出名の選別方針</param>
    /// <param name="sourceOnly">その場では注入できず、単体ソースと利用側の再ビルドを必要とする候補の収集先</param>
    /// <returns>注入可能と判定された候補の列</returns>
    public static IReadOnlyList<MutationCandidate> Collect(
        SyntaxNode root,
        SemanticModel model,
        IReadOnlyList<IMutationOperator> operators,
        MutationPolicy policy,
        List<MutationCandidate>? sourceOnly = null
    )
    {
        var allowed = operators.Where(o => policy.AllowsOperator(o.Name)).ToArray();
        var candidates = new List<MutationCandidate>();
        foreach (var node in root.DescendantNodesAndSelf())
        {
            foreach (var mutationOperator in allowed)
            {
                foreach (var candidate in mutationOperator.Candidates(node, model))
                {
                    Select(candidate, model, policy, candidates, sourceOnly);
                }
            }
        }

        return candidates;
    }

    /// <summary>範囲内の候補を高速経路か単体ソース経路のどちらか一方に割り当てる</summary>
    private static void Select(MutationCandidate candidate, SemanticModel model, MutationPolicy policy, List<MutationCandidate> fast, List<MutationCandidate>? sourceOnly)
    {
        if ((policy.ChangedLinesOnly && !IncludesChangedLine(candidate, policy, model.SyntaxTree.FilePath)) || InsideIgnoredCall(candidate, policy))
        {
            return;
        }

        if (IsAdmissible(candidate, model) && StatementContexts.Normalize(candidate, model) is { } normalized)
        {
            fast.Add(normalized);
        }
        else
        {
            sourceOnly?.Add(candidate);
        }
    }

    /// <summary>報告範囲と変わった行の重なり</summary>
    /// <param name="candidate">選別対象の変異</param>
    /// <param name="policy">変更行の選別方針</param>
    /// <param name="filePath">対象の構文木の絶対 path</param>
    /// <returns>報告範囲が変更行と重なるなら真</returns>
    private static bool IncludesChangedLine(MutationCandidate candidate, MutationPolicy policy, string filePath)
    {
        var span = candidate.ReportTarget.GetLocation().GetLineSpan();
        return policy.IncludesSpan(filePath, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1);
    }

    /// <summary>無視指定の呼び出しの引数の中かの判定</summary>
    private static bool InsideIgnoredCall(MutationCandidate candidate, MutationPolicy policy)
    {
        if (!policy.HasIgnoredMethods)
        {
            return false;
        }

        var start = candidate.ReportTarget is ExpressionStatementSyntax statement ? statement.Expression : candidate.ReportTarget;
        return start
            .AncestorsAndSelf()
            .OfType<InvocationExpressionSyntax>()
            .Any(invocation => policy.IgnoresMethod(CalleeName(invocation)))
            || (start is AwaitExpressionSyntax { Expression: InvocationExpressionSyntax awaited }
                && policy.IgnoresMethod(CalleeName(awaited)));
    }

    /// <summary>呼び出し先の単純名の取り出し</summary>
    private static string CalleeName(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            _ => "",
        };

    /// <summary>文脈の禁則と意味検査を通る候補かの判定</summary>
    private static bool IsAdmissible(MutationCandidate candidate, SemanticModel model) =>
        AdmissionFailure(candidate, model) is null;

    /// <summary>schemata が演算子の候補を注入しない理由。注入するなら不在</summary>
    /// <remarks>選別方針と compile 後の rollback は含まない。理由を持つ候補も単体の source 編集では実行できる</remarks>
    /// <param name="candidate">演算子が生成した、文脈への正規化の前の候補</param>
    /// <param name="model">対象ファイルの意味解析</param>
    /// <returns>高速経路から外す理由。注入するなら不在</returns>
    public static string? SchemataExclusion(MutationCandidate candidate, SemanticModel model) =>
        AdmissionFailure(candidate, model)
        ?? (StatementContexts.Normalize(candidate, model) is null ? "statement-context" : null);

    /// <summary>文脈の禁則か意味検査に当たる理由。当たらなければ不在</summary>
    private static string? AdmissionFailure(MutationCandidate candidate, SemanticModel model) =>
        candidate switch
        {
            MutationCandidate.ExpressionSwap swap when MutationContexts.IsForbidden(swap.Expression, model) =>
                "forbidden-context",
            MutationCandidate.ExpressionSwap swap
                when !swap.AllowsExpressionHazard && MutationContexts.HasExpressionHazard(swap.Expression) =>
                "expression-hazard",
            MutationCandidate.ExpressionSwap { SourceOnlyReason: { } reason } => reason,
            MutationCandidate.ExpressionSwap swap when LiteralReadRemoval.RequiresSource(swap, model) =>
                "last-variable-read",
            MutationCandidate.ExpressionSwap => null,
            MutationCandidate.StatementSwap swap when MutationContexts.IsForbidden(swap.Statement, model) =>
                "forbidden-context",
            MutationCandidate.StatementSwap => null,
            MutationCandidate.BodyGuard => null,
            MutationCandidate.VoidArrowSwap => null,
        };
}
