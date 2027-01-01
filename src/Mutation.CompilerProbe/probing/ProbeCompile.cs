using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Roslyn;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc の起動一つについて解釈した引数と入出力の file と要るときに一度だけ開く compilation</summary>
internal sealed class ProbeCompile
{
    /// <summary>この compile の出力を作り直せない理由(作り直せれば不在)</summary>
    private readonly string? obstacle;

    /// <summary>手書きの source でも参照する assembly でもない入力の絶対 path</summary>
    private readonly HashSet<string> auxiliary;

    /// <summary>開いた compilation と応答(まだ開いていなければ不在)</summary>
    private (ProbeSession? Session, ProbeResponse Response)? opened;

    /// <summary>引数の解釈</summary>
    /// <param name="recorded">csc の記録</param>
    internal ProbeCompile(ProbeCompilation recorded)
    {
        var directory = Path.GetDirectoryName(recorded.Project)!;
        Project = recorded.Project;
        Required = recorded.Required;
        obstacle = recorded.Obstacle;
        Parsed = CSharpCommandLineParser.Default.Parse(
            recorded.Arguments,
            directory,
            sdkDirectory: null
        );
        Directory = Parsed.BaseDirectory ?? directory;
        Sources = CompilerInputs.Sources(Parsed, Directory).ToHashSet(StringComparer.Ordinal);
        auxiliary = CompilerInputs.Auxiliary(Parsed, Directory).ToHashSet(StringComparer.Ordinal);
        Inputs =
        [
            .. CompilerInputs
                .References(Parsed, Directory)
                .Select(path => new ProbeInput(path, IsReference: true)),
            .. auxiliary.Select(path => new ProbeInput(path, IsReference: false)),
        ];
    }

    /// <summary>project の絶対 path</summary>
    internal string Project { get; }

    /// <summary>project の file 名</summary>
    internal string Name => Path.GetFileName(Project);

    /// <summary>この project の build の失敗がテストの build を失敗させるか</summary>
    internal bool Required { get; }

    /// <summary>解釈した引数</summary>
    internal CSharpCommandLineArguments Parsed { get; }

    /// <summary>相対 path の基準にする directory</summary>
    internal string Directory { get; }

    /// <summary>手書きの source の絶対 path</summary>
    internal IReadOnlySet<string> Sources { get; }

    /// <summary>
    /// 手書きの source のほかの全ての入力
    /// 同じ file を二つの役で読むなら役ごとの列挙
    /// </summary>
    internal IReadOnlyList<ProbeInput> Inputs { get; }

    /// <summary>csc が書いた assembly の絶対 path(引数が出力の名前を持たなければ不在)</summary>
    internal string? Output =>
        Parsed.OutputFileName is { } name ? Path.Combine(Parsed.OutputDirectory, name) : null;

    /// <summary>csc が書いた参照 assembly の絶対 path(書かなければ不在)</summary>
    internal string? Reference => Parsed.OutputRefFilePath;

    /// <summary>compile する source でない入力として文書を読むかの判定</summary>
    /// <param name="document">文書の絶対 path</param>
    /// <returns>additional file や resource として読めば真</returns>
    internal bool ReadsAside(string document) => auxiliary.Contains(document);

    /// <summary>
    /// compilation を開く処理
    /// 二度目から返すのは最初の結果
    /// </summary>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>開いた compilation と応答(開けなければ理由を持つ応答)</returns>
    internal async Task<(ProbeSession? Session, ProbeResponse Response)> SessionAsync(
        CancellationToken cancellation
    )
    {
        opened ??= await ProbeSession.OpenAsync(this, cancellation).ConfigureAwait(false);
        return opened.Value;
    }

    /// <summary>受け入れた compilation の出力</summary>
    /// <param name="session">開いた compilation</param>
    /// <param name="revised">入力を変えて受け入れた compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>出力か build と同じ出力を作れない理由</returns>
    internal (ProbeEmission? Emission, string? Failure) Emit(
        ProbeSession session,
        CSharpCompilation revised,
        CancellationToken cancellation
    ) => obstacle is null ? session.Emit(revised, cancellation) : (null, obstacle);
}

/// <summary>手書きの source のほかに csc が受け取る入力一つ</summary>
/// <param name="Path">file の絶対 path</param>
/// <param name="IsReference">
/// 参照する assembly かを示す値
/// 偽なら analyzer・additional file・resource など
/// </param>
internal readonly record struct ProbeInput(string Path, bool IsReference);
