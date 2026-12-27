using Microsoft.CodeAnalysis.Text;
using Mutation.Infrastructure.Roslyn;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class GeneratorExecutionFacts
{
    /// <summary>元にない nullable の昇格警告は、編集を一件ずつ抑止器に見せ、抑止されない編集だけを拒否すること</summary>
    [Test]
    public async Task Newly_promoted_warnings_are_decided_by_the_suppressor_on_each_edit()
    {
        var routes = await RoutesAsync(
            EditedSuppressor.Replace("CS1030", "CS8603"),
            ["/nullable:enable", "/warnaserror+"],
            "public class C { public string Pick(string? s, int n) => s ?? (n + 1).ToString(); }",
            ("s ?? (n + 1).ToString()", "s"),
            ("s ?? (n + 1).ToString()", "n - 1 > 0 ? s : null")
        );

        await Assert
            .That(routes)
            .IsEquivalentTo(
                [SourceRoute.Schemata, SourceRoute.Rejected],
                CollectionOrdering.Matching
            );
    }

    /// <summary>同じ文書にある通常の警告、抑止対象外の昇格警告、型の誤りを区別すること</summary>
    [Test]
    public async Task Only_errors_and_unsuppressed_promotions_reject_members()
    {
        var routes = await RoutesAsync(
            EditedSuppressor,
            ["/nullable:enable", "/warnaserror+:CS8603"],
            "public class C { public string Pick(string? s) => s ?? string.Empty; public int Count(string? x) => x?.Length ?? 0; }",
            ("s ?? string.Empty", "s"),
            ("x?.Length ?? 0", "x.Length"),
            ("x?.Length ?? 0", "false")
        );

        await Assert
            .That(routes)
            .IsEquivalentTo(
                [SourceRoute.Rejected, SourceRoute.Schemata, SourceRoute.Rejected],
                CollectionOrdering.Matching
            );
    }

    /// <summary>抑止対象の一覧を取得できない場合は、昇格警告を拒否と確定せず、他の編集も含め SDK に回すこと</summary>
    [Test]
    public async Task Unreadable_suppressions_leave_promoted_warnings_undecided()
    {
        var broken = EditedSuppressor.Replace(
            "=> [Rule];",
            "=> throw new System.InvalidOperationException();"
        );
        var routes = await RoutesAsync(
            broken,
            ["/nullable:enable", "/warnaserror+"],
            "public class C { public string Pick(string? s) => s ?? string.Empty; public int Double(int n) => n * 2; }",
            ("s ?? string.Empty", "s"),
            ("n * 2", "n / 2")
        );

        await Assert.That(routes).IsEquivalentTo([SourceRoute.Build, SourceRoute.Build]);
    }

    /// <summary>編集をまとめると隣の宣言の内容が変わる場合は、各編集を単独で検査して型の誤りを拾うこと</summary>
    [Test]
    public async Task Edits_that_disagree_on_the_combined_member_are_checked_separately()
    {
        var routes = await RoutesAsync(
            null,
            [],
            "class C { int A() => 1;int B() => 2; }",
            ("int A() => 1;", ""),
            ("2", "false")
        );

        await Assert
            .That(routes)
            .IsEquivalentTo(
                [SourceRoute.Schemata, SourceRoute.Rejected],
                CollectionOrdering.Matching
            );
    }

    /// <summary>compiler が拒否した編集を member の analyzer が受け入れても、拒否を取り消さないこと</summary>
    [Test]
    public async Task Member_analysis_cannot_override_a_compiler_error()
    {
        var routes = await RoutesAsync(
            SubtractionRule,
            [],
            "class C { int A() => 1; int B() => 2; }",
            ("1", "false"),
            ("2", "3")
        );

        await Assert
            .That(routes)
            .IsEquivalentTo(
                [SourceRoute.Rejected, SourceRoute.Schemata],
                CollectionOrdering.Matching
            );
    }

    /// <summary>compiler が拒否した編集で文書の analyzer が例外を出す場合も、別の編集を巻き込まないこと</summary>
    [Test]
    public async Task Document_analysis_skips_rejected_edits()
    {
        var routes = await RoutesAsync(
            DocumentRule,
            [],
            "class C { int A() => 1; int B() => 2; }",
            ("1", "true - 1"),
            ("2", "3")
        );

        await Assert
            .That(routes)
            .IsEquivalentTo(
                [SourceRoute.Rejected, SourceRoute.Schemata],
                CollectionOrdering.Matching
            );
    }

    /// <summary>analyzer が診断の一覧を返せないとき、検査を省いて候補を受け入れないこと</summary>
    [Test]
    public async Task Unreadable_supported_diagnostics_require_the_build()
    {
        var broken = CrashingRule.Replace(
            "=> [Rule];",
            "=> throw new InvalidOperationException();"
        );
        var routes = await RoutesAsync(
            broken,
            [],
            "class C { int Apply(int n) => n + 1; }",
            ("n + 1", "n - 1")
        );

        await Assert.That(routes).IsEquivalentTo([SourceRoute.Build]);
    }

    /// <summary>重大度を設定できない警告を持つ analyzer の実行に失敗した場合は、ビルドの成否を確定しないこと</summary>
    [Test]
    public async Task Non_configurable_warning_analyzers_cannot_be_skipped()
    {
        var rule = CrashingRule.Replace(
            "DiagnosticSeverity.Info, true",
            "DiagnosticSeverity.Warning, true, customTags: [WellKnownDiagnosticTags.NotConfigurable]"
        );
        var routes = await RoutesAsync(
            rule,
            [],
            "class C { int Apply(int n) => n + 1; }",
            ("n + 1", "n - 1")
        );

        await Assert.That(routes).IsEquivalentTo([SourceRoute.Build]);
    }

    /// <summary>同じ analyzer が Error も出し得る場合でも、編集による通常の警告は拒否や analyzer の例外と区別すること</summary>
    [Test]
    public async Task Ordinary_analyzer_warnings_are_not_failures()
    {
        var routes = await RoutesAsync(
            SubtractionRule,
            [],
            "class C { int seed = System.Environment.TickCount + 1; int Apply(int n) => n + 2; }",
            ("TickCount + 1", "TickCount / 1"),
            ("n + 2", "n / 2")
        );

        await Assert.That(routes).IsEquivalentTo([SourceRoute.Schemata, SourceRoute.Schemata]);
    }

    /// <summary>一つの文書に対する独立な置換の、SDK での再検査と拒否を区別した実行経路</summary>
    private static async Task<SourceRoute[]> RoutesAsync(
        string? plugin,
        string[] options,
        string source,
        params (string Before, string After)[] edits
    )
    {
        var directory = Directory.CreateTempSubdirectory("mutation-source-admission");
        try
        {
            var target = await LoadTargetAsync(
                directory.FullName,
                plugin,
                options,
                [("Number.cs", source)]
            );
            var tree = target.SourceTrees.Single();
            var text = await tree.GetTextAsync();
            using var admission = SourceAdmission.Open(target, CancellationToken.None);
            return await admission.RouteAsync(
                edits
                    .Select(edit =>
                    {
                        var span = new TextSpan(
                            source.IndexOf(edit.Before, StringComparison.Ordinal),
                            edit.Before.Length
                        );
                        return (
                            tree,
                            tree.WithChangedText(text.WithChanges(new TextChange(span, edit.After)))
                        );
                    })
                    .ToArray(),
                CancellationToken.None
            );
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
