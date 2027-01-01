using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.CompilerProbe;

/// <summary>
/// 警告を Error に上げない診断の設定
/// 抑止された警告を csc と同じく Error にしないための設定(抑止器を走らせない出力用)
/// </summary>
internal static class EmitDiagnosticOptions
{
    /// <summary>警告を Error に上げる設定を全体の設定と診断ごとの設定と文書ごとの設定から外した compilation</summary>
    internal static CSharpCompilation Unescalated(CSharpCompilation compilation)
    {
        var options = compilation.Options;
        return compilation.WithOptions(
            options
                .WithGeneralDiagnosticOption(
                    options.GeneralDiagnosticOption == ReportDiagnostic.Error
                        ? ReportDiagnostic.Default
                        : options.GeneralDiagnosticOption
                )
                .WithSpecificDiagnosticOptions(
                    options.SpecificDiagnosticOptions.Select(pair =>
                        KeyValuePair.Create(pair.Key, Unescalated(pair.Value))
                    )
                )
                .WithSyntaxTreeOptionsProvider(
                    options.SyntaxTreeOptionsProvider is { } provider
                        ? new UnescalatedTreeOptions(provider)
                        : null
                )
        );
    }

    /// <summary>Error を Warning に下げた診断の重さ</summary>
    private static ReportDiagnostic Unescalated(ReportDiagnostic report) =>
        report == ReportDiagnostic.Error ? ReportDiagnostic.Warn : report;

    /// <summary>
    /// 文書ごとの診断の設定で Error を Warning に下げた設定
    /// 生成された code かの判定はそのまま使用
    /// </summary>
    /// <param name="inner">元の文書ごとの設定</param>
    private sealed class UnescalatedTreeOptions(SyntaxTreeOptionsProvider inner)
        : SyntaxTreeOptionsProvider
    {
        /// <inheritdoc/>
        public override GeneratedKind IsGenerated(
            SyntaxTree tree,
            CancellationToken cancellationToken
        ) => inner.IsGenerated(tree, cancellationToken);

        /// <inheritdoc/>
        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity
        )
        {
            var found = inner.TryGetDiagnosticValue(
                tree,
                diagnosticId,
                cancellationToken,
                out severity
            );
            severity = Unescalated(severity);
            return found;
        }

        /// <inheritdoc/>
        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity
        )
        {
            var found = inner.TryGetGlobalDiagnosticValue(
                diagnosticId,
                cancellationToken,
                out severity
            );
            severity = Unescalated(severity);
            return found;
        }
    }
}
