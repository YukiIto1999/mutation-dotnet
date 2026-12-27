extern alias compilerProbe;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mutation.Protocol;
using TUnit.Core;
using ProbeLoop = compilerProbe::Mutation.CompilerProbe.ProbeLoop;

namespace Mutation.Tests;

/// <summary>compiler の検査器が csc と同じ analyzer と抑止器と診断の重さで編集を判定することの検査</summary>
/// <remarks>
/// 検査用の analyzer は、数値 42 の literal に警告 SV0001 を、呼ばれない private method に compilation の終わりで警告 SV0002 を出す。
/// 抑止器は method `Quiet` の中の SV0001 を抑える。csc の引数は `/warnaserror+` で警告を error に昇格する
/// </remarks>
public sealed partial class CompilerProbeAnalysisFacts
{
    /// <summary>対象の source</summary>
    private const string Subject = """
        namespace Sample;

        public static class Subject
        {
            public static int Pick(int value)
            {
                if (value > 0)
                {
                    return Helper(value);
                }

                return 1;
            }

            public static int Quiet(int value)
            {
                return value + 1;
            }

            private static int Helper(int value) => value * 2;
        }
        """;

    /// <summary>検査用の analyzer と抑止器の source</summary>
    private const string Analyzers = """
        using System.Collections.Concurrent;
        using System.Collections.Immutable;
        using Microsoft.CodeAnalysis;
        using Microsoft.CodeAnalysis.CSharp;
        using Microsoft.CodeAnalysis.CSharp.Syntax;
        using Microsoft.CodeAnalysis.Diagnostics;
        using Microsoft.CodeAnalysis.Operations;

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class MagicAnalyzer : DiagnosticAnalyzer
        {
            private static readonly DiagnosticDescriptor Magic = new("SV0001", "magic", "magic number", "test", DiagnosticSeverity.Warning, true);
            private static readonly DiagnosticDescriptor Unused = new("SV0002", "unused", "unused private method", "test", DiagnosticSeverity.Warning, true,
                customTags: new[] { WellKnownDiagnosticTags.CompilationEnd });

            public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Magic, Unused);

            public override void Initialize(AnalysisContext context)
            {
                context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
                context.EnableConcurrentExecution();
                context.RegisterSyntaxNodeAction(node =>
                {
                    if (node.Node is LiteralExpressionSyntax { Token.ValueText: "43" })
                    {
                        throw new System.InvalidOperationException("cannot inspect literal");
                    }
                    if (node.Node is LiteralExpressionSyntax { Token.ValueText: "42" })
                    {
                        node.ReportDiagnostic(Diagnostic.Create(Magic, node.Node.GetLocation()));
                    }
                }, SyntaxKind.NumericLiteralExpression);
                context.RegisterCompilationStartAction(start =>
                {
                    var invoked = new ConcurrentDictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
                    var methods = new ConcurrentBag<IMethodSymbol>();
                    start.RegisterOperationAction(operation => invoked.TryAdd(((IInvocationOperation)operation.Operation).TargetMethod.OriginalDefinition, true),
                        OperationKind.Invocation);
                    start.RegisterSymbolAction(symbol =>
                    {
                        if (symbol.Symbol is IMethodSymbol { DeclaredAccessibility: Accessibility.Private, MethodKind: MethodKind.Ordinary } method)
                        {
                            methods.Add(method);
                        }
                    }, SymbolKind.Method);
                    start.RegisterCompilationEndAction(end =>
                    {
                        foreach (var method in methods)
                        {
                            if (!invoked.ContainsKey(method))
                            {
                                end.ReportDiagnostic(Diagnostic.Create(Unused, method.Locations[0]));
                            }
                        }
                    });
                });
            }
        }

        [DiagnosticAnalyzer(LanguageNames.CSharp)]
        public sealed class QuietSuppressor : DiagnosticSuppressor
        {
            private static readonly SuppressionDescriptor Quiet = new("SVS001", "SV0001", "quiet methods may use magic numbers");

            public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => ImmutableArray.Create(Quiet);

            public override void ReportSuppressions(SuppressionAnalysisContext context)
            {
                foreach (var diagnostic in context.ReportedDiagnostics)
                {
                    var node = diagnostic.Location.SourceTree?.GetRoot(context.CancellationToken).FindNode(diagnostic.Location.SourceSpan);
                    if (node?.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText == "Quiet")
                    {
                        context.ReportSuppression(Suppression.Create(Quiet, diagnostic));
                    }
                }
            }
        }
        """;

    /// <summary>compiler が受け入れ analyzer の昇格した警告だけが拒む編集は、検査器が error として返す</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_edit_only_a_promoted_analyzer_warning_rejects_is_an_error()
    {
        var (opened, edited) = await ProbeAsync("return 1;", "return 42;");

        await Assert.That(opened.Failure).IsNull();
        await Assert.That(edited.Failure).IsNull();
        await Assert.That(edited.Errors!.Select(error => error.Id)).IsEquivalentTo(["SV0001"]);
    }

    /// <summary>警告を昇格する設定でも、編集で発生した analyzer の例外は拒否の証拠にならないこと</summary>
    [Test]
    public async Task An_analyzer_exception_leaves_the_edit_undecided()
    {
        var (opened, edited) = await ProbeAsync("return 1;", "return 43;");

        await Assert.That(opened.Failure).IsNull();
        await Assert.That(edited.Failure).Contains("analyzer が例外");
        await Assert.That(edited.Errors).IsNull();
    }

    /// <summary>抑止器が抑える診断は、昇格した警告でも編集を拒まない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_diagnostic_the_suppressor_removes_does_not_reject_the_edit()
    {
        var (_, edited) = await ProbeAsync("value + 1", "value + 42");

        await Assert.That(edited.Failure).IsNull();
        await Assert.That(edited.Errors!).IsEmpty();
    }

    /// <summary>compilation の終わりに報告する analyzer の診断は、編集した文書の本体の中の編集でも落とさない</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_compilation_end_diagnostic_caused_by_a_body_edit_rejects_the_edit()
    {
        var (_, edited) = await ProbeAsync("return Helper(value);", "return value;");

        await Assert.That(edited.Failure).IsNull();
        await Assert.That(edited.Errors!.Select(error => error.Id)).IsEquivalentTo(["SV0002"]);
    }

    /// <summary>source を pdb に埋め込む build でも、検査器は開いて編集を判定する</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_build_that_embeds_sources_in_the_pdb_is_probed()
    {
        var (opened, edited) = await ProbeAsync(
            "return 1;",
            "return 42;",
            "/debug:portable",
            "/embed"
        );

        await Assert.That(opened.Failure).IsNull();
        await Assert.That(edited.Errors!.Select(error => error.Id)).IsEquivalentTo(["SV0001"]);
    }

    /// <summary>検査器を開いて編集一件を調べた応答</summary>
    /// <param name="find">置き換える text。最初の出現を置き換える</param>
    /// <param name="replacement">挿入する text</param>
    /// <param name="extra">csc に足す引数</param>
    /// <returns>開く要求と調べる要求の応答</returns>
    private static async Task<(ProbeResponse Opened, ProbeResponse Edited)> ProbeAsync(
        string find,
        string replacement,
        params string[] extra
    )
    {
        var directory = Directory.CreateTempSubdirectory("mutation-probe-analysis-");
        try
        {
            var source = Path.Combine(directory.FullName, "Subject.cs");
            var bytes = Encoding.UTF8.GetBytes(Subject);
            await File.WriteAllBytesAsync(source, bytes).ConfigureAwait(false);
            var analyzer = Path.Combine(directory.FullName, "SampleAnalyzers.dll");
            EmitAnalyzers(analyzer);
            string[] arguments =
            [
                "/target:library",
                "/warnaserror+",
                "/deterministic+",
                $"/out:{Path.Combine(directory.FullName, "obj", "Sample.dll")}",
                $"/analyzer:{analyzer}",
                .. extra,
                .. Platform("System.Runtime.dll", "System.Private.CoreLib.dll")
                    .Select(reference => $"/reference:{reference}"),
                source,
            ];
            var start = Subject.IndexOf(find, StringComparison.Ordinal);
            var edit = new ProbeEdit(
                source,
                Convert.ToHexStringLower(SHA256.HashData(bytes)),
                start,
                find.Length,
                replacement
            );
            var requests = string.Join(
                '\n',
                JsonSerializer.Serialize(
                    new ProbeRequest(
                        Open: new ProbeSetup(
                            [
                                new ProbeCompilation(
                                    Path.Combine(directory.FullName, "Sample.csproj"),
                                    arguments,
                                    null,
                                    Required: true
                                ),
                            ],
                            0,
                            directory.FullName,
                            []
                        )
                    ),
                    CompilerProbeContract.Json
                ),
                JsonSerializer.Serialize(
                    new ProbeRequest(
                        Check: new ProbeCheck(edit, Path.Combine(directory.FullName, "emitted"))
                    ),
                    CompilerProbeContract.Json
                )
            );
            using var input = new StringReader(requests);
            await using var output = new StringWriter();
            await ProbeLoop.RunAsync(input, output, CancellationToken.None).ConfigureAwait(false);
            var responses = output
                .ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line =>
                    JsonSerializer.Deserialize<ProbeResponse>(line, CompilerProbeContract.Json)!
                )
                .ToArray();
            return (responses[0], responses[1]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
