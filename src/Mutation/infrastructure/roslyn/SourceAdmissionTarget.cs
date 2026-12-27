using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>候補の振り分けのための、対象の analyzer と generator の読み込みと、元の compilation の確認</summary>
internal sealed partial class SourceAdmission : IDisposable
{
    /// <summary>analyzer と generator を読み込んだ load context</summary>
    private GeneratorExecution.GeneratorLoadContext? Context { get; init; }

    /// <summary>編集が generator の出力を変えるかの検査。generator が無ければ不在</summary>
    private EditedGeneratorInputs? GeneratorInputs { get; init; }

    /// <summary>元の compilation に compiler が解決できない型か member があるかの、一度だけの検査</summary>
    private Task<bool>? unresolved;

    /// <summary>対象の analyzer と generator の読み込み</summary>
    /// <param name="target">元の compilation とコンパイラ引数</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>検査。csc と同じ analyzer を読み込めなければ、全ての編集を SDK ビルドへ回す検査</returns>
    internal static SourceAdmission Open(LoadedTarget target, CancellationToken cancellation)
    {
        var arguments = target.Arguments;
        var ordinary = target.OriginalCompilation.WithOptions(arguments.CompilationOptions);
        try
        {
            var config = GeneratorOptions.Read(arguments.AnalyzerConfigPaths);
            ordinary = ordinary.WithOptions(
                ordinary.Options.WithSyntaxTreeOptionsProvider(config?.DiagnosticOptions)
            );
            var context = new GeneratorExecution.GeneratorLoadContext();
            var loaded = TargetAnalyzers.Load(arguments, config, context);
            return new SourceAdmission(ordinary, loaded)
            {
                Context = context,
                GeneratorInputs =
                    loaded.Failure is null && !loaded.Generators.IsEmpty
                        ? new EditedGeneratorInputs(
                            ordinary,
                            target,
                            loaded.Generators,
                            loaded.Options.AdditionalFiles,
                            config,
                            cancellation
                        )
                        : null,
            };
        }
        catch (Exception failure)
            when (failure is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return new SourceAdmission(
                ordinary,
                new TargetAnalyzers([], [], new AnalyzerOptions([]), failure.Message)
            );
        }
    }

    /// <summary>元の compilation に、設定で重さを変えられない compiler の Error があるか</summary>
    /// <remarks>
    /// 解決できない型は、それを使う別の member の Error を compiler に黙らせるので、範囲の検査を信頼できない。
    /// analyzer の Error と警告から昇格した Error は他の場所の診断を消さない。範囲に入る編集は拒否と結論し、入らない編集の結論は変わらないので、ここでは調べない
    /// </remarks>
    private Task<bool> UnresolvedAsync(CancellationToken cancellation)
    {
        lock (starting)
        {
            return unresolved ??= Task.Run(
                () =>
                    ordinary
                        .GetDiagnostics(cancellation)
                        .Any(d =>
                            d
                                is {
                                    IsSuppressed: false,
                                    Severity: DiagnosticSeverity.Error,
                                    DefaultSeverity: DiagnosticSeverity.Error
                                }
                        ),
                cancellation
            );
        }
    }

    /// <inheritdoc />
    public void Dispose() => Context?.Unload();
}
