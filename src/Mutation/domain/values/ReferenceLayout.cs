namespace Mutation.Domain;

/// <summary>
/// 基準経路の作業領域の配置
/// 元の root 群を相対の位置関係のまま写した複写を持つ配置
/// </summary>
/// <param name="Scratch">基準経路が所有する作業 directory(走行の前には存在しなかったもの)</param>
/// <param name="Source">元の root 群から一度だけ複写した build しない原本の directory</param>
/// <param name="Workspace">原本から写し直して build とテストを行う directory</param>
/// <param name="Base">元の root 群に共通する祖先 directory(複写の相対 path の基点)</param>
/// <param name="Roots">複写した元の root の絶対 path</param>
/// <param name="Files">複写した通常の file への基点からの相対 path</param>
/// <param name="Links">
/// 複写した symbolic link への基点からの相対 path
/// link 先は同じ root の中の相対 path だけ
/// </param>
public sealed record ReferenceLayout(
    string Scratch,
    string Source,
    string Workspace,
    string Base,
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Links
)
{
    /// <summary>複写しなかった無視対象の絶対 path の列</summary>
    /// <value>全体が無視された directory を含む照合対象</value>
    public IReadOnlyList<string> IgnoredPaths { get; init; } = [];

    /// <summary>
    /// 道具が報告と中間物を書く directory の絶対 path
    /// 複写する project を含むなら入力と区別できないので不在
    /// </summary>
    public string? OutputRoot { get; init; }

    /// <summary>根拠を確かめずに省くと利用者が宣言した無視対象</summary>
    public IgnoredOmissions Omissions { get; init; } = IgnoredOmissions.None;

    /// <summary>元の path の作業領域での path</summary>
    /// <param name="original">元の root の中の絶対 path</param>
    /// <returns>作業領域での絶対 path</returns>
    public string ToWorkspace(string original) =>
        Path.GetFullPath(
            Path.Combine(Workspace, Path.GetRelativePath(Base, Path.GetFullPath(original)))
        );

    /// <summary>作業領域に写した全 file の絶対 path の集合</summary>
    public IReadOnlySet<string> WorkspaceFiles =>
        Files
            .Select(file => Path.GetFullPath(Path.Combine(Workspace, file)))
            .ToHashSet(StringComparer.Ordinal);
}

/// <summary>テストを新規 process で実行するテスト基盤ごとの起動の形</summary>
public enum NativeRunner
{
    /// <summary>Microsoft.Testing.Platform のテスト実行体の直接起動</summary>
    TestingPlatformApplication,

    /// <summary>VSTest の `dotnet test` でのテスト project の実行</summary>
    Vstest,
}

/// <summary>build したテスト project を新規 process で実行するための特定</summary>
/// <param name="Runner">起動の形</param>
/// <param name="TestProject">作業領域でのテスト project の絶対 path</param>
/// <param name="TargetPath">MSBuild が評価したテスト assembly の絶対 path</param>
/// <param name="Configuration">build 構成の名前</param>
public sealed record NativeTestLaunch(
    NativeRunner Runner,
    string TestProject,
    string TargetPath,
    string Configuration
)
{
    /// <summary>一つの framework を選んだ走行で native VSTest の再実行にも適用する framework</summary>
    public string? TargetFramework { get; init; }

    /// <summary>テスト基盤自身がテスト識別子による選択を受け付けるか</summary>
    public bool SelectsByUid => Runner == NativeRunner.TestingPlatformApplication;
}

/// <summary>作業領域での build 一回の成果</summary>
/// <param name="Sut">対象 project の csc 呼び出し</param>
/// <param name="Launch">テストの起動の特定</param>
/// <param name="BinlogPath">build の binlog の path</param>
public sealed record ReferenceBuild(CscInvocation Sut, NativeTestLaunch Launch, string BinlogPath);
