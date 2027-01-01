using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Diagnostics.Telemetry;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集のビルドを失敗させ得る診断の出どころの区分</summary>
/// <param name="Member">編集を含む member の範囲で検査する analyzer と抑止器(symbol の動作を持たないもの)</param>
/// <param name="Type">編集を含む最も外側の型の全ての宣言で検査する analyzer と抑止器(symbol の動作を持つもの)</param>
/// <param name="Document">
/// 文書全体で検査する analyzer と抑止器
/// semantic model 全体を見る動作を持つもの
/// </param>
/// <param name="Whole">
/// compilation 全体で検査する analyzer と抑止器
/// compilation 終了か symbol 終了の動作を持つもの
/// </param>
/// <param name="Suppressors">昇格した警告を外し得る抑止器</param>
/// <param name="Checked">
/// 元版の全体検査に使う analyzer と抑止器
/// Error になり得る診断を持つもの全て
/// </param>
/// <param name="CompilerWide">未使用の field と event の警告が Error になり得るか</param>
internal sealed record AdmissionReach(
    ImmutableArray<DiagnosticAnalyzer> Member,
    ImmutableArray<DiagnosticAnalyzer> Type,
    ImmutableArray<DiagnosticAnalyzer> Document,
    ImmutableArray<DiagnosticAnalyzer> Whole,
    ImmutableArray<DiagnosticAnalyzer> Suppressors,
    ImmutableArray<DiagnosticAnalyzer> Checked,
    bool CompilerWide
)
{
    /// <summary>compilation 全体の解析でしか現れない compiler の警告</summary>
    private static readonly string[] CompilationLevelWarnings =
    [
        "CS0169",
        "CS0414",
        "CS0649",
        "CS0067",
        "CS9113",
    ];

    /// <summary>compilation 全体の解析でしか現れない compiler の警告か</summary>
    /// <param name="id">診断の ID</param>
    /// <returns>該当すれば真</returns>
    internal static bool IsCompilationLevel(string id) =>
        CompilationLevelWarnings.Contains(id, StringComparer.Ordinal);

    /// <summary>設定と各 analyzer の登録から編集ごとに走らせる範囲の決定</summary>
    /// <remarks>
    /// 範囲を絞った Roslyn の解析では範囲と交わる宣言を持つ symbol (編集を含む member を囲む型を含む) の symbol の動作を実行
    /// 範囲を絞った解析では範囲の外の診断を破棄
    /// 型の symbol の動作は型の全ての宣言を読み別の member や別の partial 宣言に報告し得るので symbol の動作を持つ analyzer の検査範囲は型の全ての宣言
    /// 実効の重大度が Error になり得ない診断しか持たない analyzer はビルドを失敗させないので走行の対象外
    /// ただし analyzer の例外 AD0001 が Error になる設定では例外を観測するため編集ごとの範囲で全 analyzer を実行
    /// </remarks>
    /// <param name="ordinary">対象の設定を反映した元の compilation</param>
    /// <param name="analyzers">対象が読み込む analyzer と抑止器</param>
    /// <param name="options">analyzer の実行設定</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>範囲ごとの analyzer の組</returns>
    internal static async Task<AdmissionReach> ComputeAsync(
        CSharpCompilation ordinary,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        CompilationWithAnalyzersOptions? options,
        CancellationToken cancellation
    )
    {
        var severity = new EffectiveSeverity(ordinary, cancellation);
        var suppressors = analyzers
            .OfType<DiagnosticSuppressor>()
            .Cast<DiagnosticAnalyzer>()
            .ToImmutableArray();
        var compilerWide = CompilationLevelWarnings.Any(id =>
            severity.CanFail(id, DiagnosticSeverity.Warning, enabledByDefault: true)
        );
        var reporting = Reporting(analyzers, severity);
        if (reporting.IsEmpty || options is null)
        {
            return new AdmissionReach([], [], [], [], suppressors, suppressors, compilerWide);
        }

        var member = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
        var type = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
        var document = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
        var whole = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
        var telemetry = ordinary.WithAnalyzers(reporting, options);
        foreach (var analyzer in reporting)
        {
            var actions = await telemetry
                .GetAnalyzerTelemetryInfoAsync(analyzer, cancellation)
                .ConfigureAwait(false);
            if (IsCompilationWide(actions) && severity.CanFailAny(analyzer))
            {
                whole.Add(analyzer);
            }

            var documentWide =
                actions.SemanticModelActionsCount > 0 || actions.SyntaxTreeActionsCount > 0;
            if (documentWide)
            {
                document.Add(analyzer);
            }

            if (actions.SymbolActionsCount > 0)
            {
                type.Add(analyzer);
            }
            else if (!documentWide)
            {
                member.Add(analyzer);
            }
        }

        return new AdmissionReach(
            With(member, suppressors),
            With(type, suppressors),
            With(document, suppressors),
            With(whole, suppressors),
            suppressors,
            [.. reporting, .. suppressors],
            compilerWide
        );
    }

    /// <summary>
    /// Error になり得る診断を報告する analyzer
    /// AD0001 が Error になり得る設定では抑止器以外の全て
    /// </summary>
    private static ImmutableArray<DiagnosticAnalyzer> Reporting(
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        EffectiveSeverity severity
    )
    {
        var crashFails = severity.CanFail(
            "AD0001",
            DiagnosticSeverity.Warning,
            enabledByDefault: true
        );
        return analyzers
            .Where(a => a is not DiagnosticSuppressor && (crashFails || severity.CanFailAny(a)))
            .ToImmutableArray();
    }

    /// <summary>
    /// compilation 全体を見終えてから報告し得る動作の有無
    /// compilation 全体の検査が要る印
    /// </summary>
    private static bool IsCompilationWide(AnalyzerTelemetryInfo actions) =>
        actions.CompilationEndActionsCount > 0
        || actions.SymbolEndActionsCount > 0
        || actions.CompilationActionsCount > 0;

    /// <summary>検査する analyzer があるときだけ抑止器を加えた組</summary>
    private static ImmutableArray<DiagnosticAnalyzer> With(
        ImmutableArray<DiagnosticAnalyzer>.Builder analyzers,
        ImmutableArray<DiagnosticAnalyzer> suppressors
    ) => analyzers.Count == 0 ? [] : [.. analyzers, .. suppressors];

    /// <summary>compiler の設定と analyzer config から読む診断の実効の重大度</summary>
    private sealed class EffectiveSeverity(
        CSharpCompilation compilation,
        CancellationToken cancellation
    )
    {
        /// <summary>
        /// 報告する診断のどれかが Error になり得るかの判定
        /// 読めない analyzer は安全側に倒して真
        /// </summary>
        internal bool CanFailAny(DiagnosticAnalyzer analyzer)
        {
            try
            {
                return analyzer.SupportedDiagnostics.Any(d =>
                    CanFail(d.Id, d.DefaultSeverity, d.IsEnabledByDefault)
                    || (
                        d.CustomTags.Contains(WellKnownDiagnosticTags.NotConfigurable)
                        && d.DefaultSeverity >= DiagnosticSeverity.Warning
                    )
                );
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                return true;
            }
        }

        /// <summary>どれかの文書でこの診断が Error になり得るか</summary>
        /// <remarks>warnaserror の個別の除外は区別せず全体の warnaserror では警告を全て Error になり得るとみなす扱い</remarks>
        internal bool CanFail(string id, DiagnosticSeverity defaultSeverity, bool enabledByDefault)
        {
            var options = compilation.Options;
            var provider = options.SyntaxTreeOptionsProvider;
            var configured = options.SpecificDiagnosticOptions.TryGetValue(id, out var specific)
                ? specific
                : ReportDiagnostic.Default;
            if (
                provider is not null
                && provider.TryGetGlobalDiagnosticValue(id, cancellation, out var global)
            )
                configured = global;
            foreach (var tree in compilation.SyntaxTrees)
            {
                var report =
                    provider is not null
                    && provider.TryGetDiagnosticValue(tree, id, cancellation, out var local)
                        ? local
                        : configured;
                if (report == ReportDiagnostic.Default)
                    report = Default(defaultSeverity, enabledByDefault);
                if (
                    report == ReportDiagnostic.Error
                    || (
                        report == ReportDiagnostic.Warn
                        && options.GeneralDiagnosticOption == ReportDiagnostic.Error
                    )
                )
                    return true;
            }

            return false;
        }

        /// <summary>設定のない診断の既定の扱い</summary>
        private static ReportDiagnostic Default(
            DiagnosticSeverity severity,
            bool enabledByDefault
        ) =>
            !enabledByDefault
                ? ReportDiagnostic.Suppress
                : severity switch
                {
                    DiagnosticSeverity.Error => ReportDiagnostic.Error,
                    DiagnosticSeverity.Warning => ReportDiagnostic.Warn,
                    DiagnosticSeverity.Info => ReportDiagnostic.Info,
                    _ => ReportDiagnostic.Hidden,
                };
    }
}
