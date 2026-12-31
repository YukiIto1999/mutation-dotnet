using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.TestNames;

/// <summary>テストメソッドの名前に付いた識別子の下線の診断の抑止</summary>
/// <remarks>
/// 理由: テストメソッドの名前は検証する仕様を表すスネークケースの文
/// TUnit のテスト属性を付けたメソッドの名前の CA1707 だけの抑止
/// ヘルパーの名前・引数・型の名前の CA1707 の残存
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestMethodNameSuppressor : DiagnosticSuppressor
{
    /// <summary>テスト属性を付けたメソッドの名前の抑止規則</summary>
    private static readonly SuppressionDescriptor Rule = new(
        id: "TESTNAME001",
        suppressedDiagnosticId: "CA1707",
        justification: "テストメソッドの名前は、検証する仕様を表すスネークケースの文である。"
    );

    /// <summary>TUnit の全てのテスト属性の基底の型の metadata 名</summary>
    private const string BaseTestAttributeName = "TUnit.Core.BaseTestAttribute";

    /// <summary>対応する抑止規則</summary>
    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = [Rule];

    /// <summary>テストメソッドの名前に付いた CA1707 の抑止</summary>
    /// <param name="context">抑止解析 context</param>
    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (
            context.Compilation.GetTypeByMetadataName(BaseTestAttributeName)
            is not { } baseTestAttribute
        )
            return;
        foreach (
            var diagnostic in context.ReportedDiagnostics.Where(diagnostic =>
                NamesTestMethod(diagnostic, baseTestAttribute, context)
            )
        )
            context.ReportSuppression(Suppression.Create(Rule, diagnostic));
    }

    /// <summary>診断がテスト属性を付けたメソッドの名前に付いているかの判定</summary>
    /// <param name="diagnostic">CA1707 の診断</param>
    /// <param name="baseTestAttribute">TUnit のテスト属性の基底の型</param>
    /// <param name="context">抑止解析 context</param>
    /// <returns>診断の位置がテスト属性を付けたメソッドの名前の識別子なら true</returns>
    private static bool NamesTestMethod(
        Diagnostic diagnostic,
        INamedTypeSymbol baseTestAttribute,
        SuppressionAnalysisContext context
    )
    {
        if (diagnostic.Location.SourceTree is not { } tree)
            return false;
        var token = tree.GetRoot(context.CancellationToken)
            .FindToken(diagnostic.Location.SourceSpan.Start);
        if (token.Parent is not MethodDeclarationSyntax method || method.Identifier != token)
            return false;
        var symbol = context
            .GetSemanticModel(tree)
            .GetDeclaredSymbol(method, context.CancellationToken);
        return symbol is not null
            && symbol
                .GetAttributes()
                .Any(attribute => DerivesFrom(attribute.AttributeClass, baseTestAttribute));
    }

    /// <summary>型が基底の型そのものかその派生であるかの判定</summary>
    /// <param name="type">属性の型</param>
    /// <param name="baseType">基底の型</param>
    /// <returns>型かその基底の連鎖のどれかが基底の型のときの true</returns>
    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
                return true;
        }
        return false;
    }
}
