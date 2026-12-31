using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Mutation.TestNames;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>テストメソッドの名前だけに絞った CA1707 の抑止の検査</summary>
/// <remarks>SDK の CA1707 に抑止が効くことの確認は、スネークケースのテストを持つこの project の警告 0 の build</remarks>
public sealed class TestNameSuppressionFacts
{
    /// <summary>TUnit のテスト属性と名前だけ同じ属性とヘルパーのメソッドを持つ source</summary>
    private const string Names = """
        public sealed class Spec_type
        {
            [TUnit.Core.Test]
            public void A_test_name_is_a_sentence(int an_argument) { }

            [Lookalike.Test]
            public void Look_alike_test_name() { }

            public void Helper_name() { }
        }

        namespace Lookalike
        {
            public sealed class TestAttribute : System.Attribute;
        }
        """;

    /// <summary>SDK の CA1707 と同じ番号と位置で、下線を含む型とメソッドと引数の名前を報告する analyzer</summary>
    private const string UnderscoreRule = """
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.Diagnostics;
        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class UnderscoreRule : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Descriptor = new("CA1707", "underscore", "{0}", "Naming",
                DiagnosticSeverity.Warning, true);
            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];
            public override void Initialize(AnalysisContext c)
            {
                c.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                c.RegisterSymbolAction(s =>
                {
                    if (s.Symbol.Name.Contains('_'))
                        s.ReportDiagnostic(Diagnostic.Create(Descriptor, s.Symbol.Locations[0], s.Symbol.Name));
                }, SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Parameter);
            }
        }
        """;

    /// <summary>TUnit のテスト属性を付けたメソッドの名前だけの抑止
    /// 引数と型とヘルパーと名前だけ同じ属性のメソッドの名前の CA1707 の残存</summary>
    [Test]
    public async Task Only_the_names_of_tunit_test_methods_escape_the_underscore_rule()
    {
        using var image = new MemoryStream();
        await Assert.That(Compile("Rule", UnderscoreRule).Emit(image).Diagnostics).IsEmpty();
        var rule = (DiagnosticAnalyzer)
            System.Reflection.Assembly.Load(image.ToArray()).CreateInstance("UnderscoreRule")!;

        var reported = await Compile("Names", Names)
            .WithAnalyzers([rule, new TestMethodNameSuppressor()])
            .GetAnalyzerDiagnosticsAsync();

        await Assert
            .That(reported.Select(it => it.GetMessage(CultureInfo.InvariantCulture)))
            .IsEquivalentTo(["Spec_type", "an_argument", "Look_alike_test_name", "Helper_name"]);
    }

    /// <summary>テスト process が読める assembly を参照する library の compilation</summary>
    /// <param name="name">assembly の名前</param>
    /// <param name="source">C# のソース</param>
    /// <returns>source だけを含む compilation</returns>
    private static CSharpCompilation Compile(string name, string source) =>
        CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            Snippet.References,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)
        );
}
