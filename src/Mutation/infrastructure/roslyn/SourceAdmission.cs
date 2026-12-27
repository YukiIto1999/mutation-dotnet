using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集が通常の build で拒否されるかの検査。csc と同じ analyzer、抑止器、診断の重さを使う</summary>
/// <remarks>
/// 編集ごとに compilation 全体へ全 analyzer をかけず、Error になり得る診断だけを編集の及ぶ範囲で調べる
/// 範囲の決め方は <see cref="AdmissionReach"/> と <see cref="EditScope"/> による
/// この file と、範囲を絞った検査の file は CLI と compiler の検査器の両方に compile される。
/// CLI は候補を schemata と単体の source のどちらで実行するかの振り分けを、検査器は記録された csc と同じ Roslyn の上での拒否の確定を、それぞれの project の file で足す
/// </remarks>
internal sealed partial class SourceAdmission
{
    private readonly CSharpCompilation ordinary;
    private readonly ImmutableArray<DiagnosticAnalyzer> analyzers;
    private readonly CompilationWithAnalyzersOptions? options;
    private readonly bool unloaded;

    /// <summary>範囲の算出を一度だけ始める排他</summary>
    private readonly Lock starting = new();
    private Task<AdmissionReach>? reach;
    private int analyzerFailed;

    /// <summary>読み込み済みの analyzer による検査</summary>
    /// <param name="ordinary">csc と同じ設定と analyzer config の診断の設定を持つ、生成した source を含む元の compilation</param>
    /// <param name="loaded">対象の analyzer と設定</param>
    internal SourceAdmission(CSharpCompilation ordinary, TargetAnalyzers loaded)
    {
        this.ordinary = ordinary;
        unloaded = loaded.Failure is not null;
        analyzers = loaded.Analyzers;
        options = analyzers.IsEmpty
            ? null
            : new CompilationWithAnalyzersOptions(
                loaded.Options,
                onAnalyzerException: (_, _, _) => Volatile.Write(ref analyzerFailed, 1),
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false
            );
    }

    /// <summary>読み込みか analyzer の実行に失敗し、以後の検査を信頼できないか</summary>
    private bool Failed => unloaded || Volatile.Read(ref analyzerFailed) != 0;

    /// <summary>範囲の算出の、最初の呼び出しでの開始</summary>
    /// <returns>範囲ごとの analyzer</returns>
    private Task<AdmissionReach> ReachAsync(CancellationToken cancellation)
    {
        lock (starting)
        {
            return reach ??= AdmissionReach.ComputeAsync(
                ordinary,
                analyzers,
                options,
                cancellation
            );
        }
    }

    /// <summary>診断の中でビルドを失敗させる最初の一件。抑止されない Error か analyzer の例外</summary>
    private static Diagnostic? Failing(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.FirstOrDefault(IsFailure);

    /// <summary>抑止されない Error または analyzer の例外か</summary>
    private static bool IsFailure(Diagnostic diagnostic) =>
        !diagnostic.IsSuppressed
        && (
            diagnostic.Severity == DiagnosticSeverity.Error || diagnostic.Id is "AD0001" or "AD0002"
        );
}
