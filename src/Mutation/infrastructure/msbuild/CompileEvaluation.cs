namespace Mutation.Infrastructure.Msbuild;

/// <summary>compile を記録し照合する project の評価一件</summary>
/// <param name="ProjectFile">project file の絶対 path</param>
/// <param name="Configuration">評価の構成</param>
/// <param name="Platform">評価の platform</param>
/// <param name="TargetFramework">評価の TFM 単一 TFM でなければ空</param>
/// <param name="Fingerprint">global property と全 property と全 item の記述の hash</param>
/// <param name="BuildFiles">project file と評価が読んだ全 import の絶対 path</param>
/// <param name="AssetsFile">restore の assets file の絶対 path 無ければ不在</param>
/// <param name="TargetPath">評価が示す実行時の成果物の絶対 path 無ければ不在</param>
/// <param name="SdkRoot">SDK と runtime と参照 pack を置く .NET の root の絶対 path</param>
/// <param name="BuildEvents">任意の command を走らせる build event を持つか</param>
/// <param name="TargetRefPath">後段が参照する reference assembly の絶対 path</param>
/// <param name="CompileDependencyCache">SDK が記録した現在の compile 入力集合の記述の path</param>
public sealed record CompileEvaluation(
    string ProjectFile,
    string Configuration,
    string Platform,
    string TargetFramework,
    string Fingerprint,
    IReadOnlyList<string> BuildFiles,
    string? AssetsFile,
    string? TargetPath,
    string SdkRoot,
    bool BuildEvents,
    string? TargetRefPath,
    string CompileDependencyCache
);

/// <summary>compile に使った compiler の実体</summary>
/// <param name="Path">csc 呼出しの実行 file の絶対 path</param>
/// <param name="Digest">実行 file と その directory の全 file の内容 hash</param>
public sealed record CompilerIdentity(string Path, string Digest);

/// <summary>保存する compile の記録一件</summary>
/// <param name="Version">記録の形式の版</param>
/// <param name="Key">project と構成と platform と TFM</param>
/// <param name="Evaluation">記録時の評価の指紋</param>
/// <param name="Compiler">compiler の実行 file の絶対 path</param>
/// <param name="Arguments">実際に走った csc の引数</param>
/// <param name="OutputPath">csc の出力の絶対 path</param>
/// <param name="Inputs">compiler の実体と入力の閉包の内容 hash</param>
/// <param name="Outputs">csc の出力と参照 assembly と実行時の成果物の内容 hash</param>
internal sealed record CompileCapture(
    int Version,
    string Key,
    string Evaluation,
    string Compiler,
    IReadOnlyList<string> Arguments,
    string OutputPath,
    string Inputs,
    string Outputs
);
