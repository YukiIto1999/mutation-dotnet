using Mutation.Domain;

namespace Mutation.Application;

/// <summary>出力 directory 配下の置き場の取り決め</summary>
/// <param name="OutputDirectory">報告と中間物を置く root</param>
/// <param name="Selection">
/// 対象ごとの中間物の置き場を差分運用の実行と全量の実行で分けるための変異対象の選別の指定
/// 生成する変異を絞る指定ごとにも置き場を分けるために使用
/// </param>
public sealed record RunLayout(string OutputDirectory, MutationSelection Selection)
{
    /// <summary>出力先を指定しない走行が報告と中間物を置く directory の名前</summary>
    public const string DefaultDirectory = ".mutation-output";

    /// <summary>報告からこの一回の走行の worker 証跡を辿る相対 path</summary>
    public string? EvidencePath { get; init; }

    /// <summary>別の試行の中間物と判定記録を保持する走行の再開記録</summary>
    internal IRunCheckpoint? Checkpoint { get; init; }

    /// <summary>
    /// 今回専用の中間物の置き場
    /// 次の走行が読む判定の保存を置く場所はここ以外
    /// </summary>
    internal string? ScratchDirectory { get; init; }

    /// <summary>対象間で共有する build の中間物の置き場</summary>
    public string WorkDirectory =>
        ScratchDirectory is { } scratch
            ? Path.Combine(scratch, "work")
            : Checkpoint?.WorkDirectory ?? Path.Combine(OutputDirectory, "work");

    /// <summary>報告の置き場(対象をまたいで一つ)</summary>
    public string ReportsDirectory => Path.Combine(OutputDirectory, "reports");

    /// <summary>対象一件の置き場の取り出し</summary>
    /// <param name="targetName">対象 project の名前</param>
    /// <returns>対象ごとに分かれた置き場の取り決め</returns>
    public TargetLayout For(string targetName) =>
        new(Checkpoint?.AttemptDirectory ?? ScratchDirectory ?? KeptRoot, targetName)
        {
            SavedDirectory = Checkpoint?.AttemptDirectory ?? KeptRoot,
        };

    /// <summary>対象ごとの置き場の root(走行の後も保持)</summary>
    /// <remarks>
    /// 差分運用の実行は全量の実行の保存と変異 assembly を上書きしないよう別の root に配置
    /// 生成する変異を絞る指定の実行も指定を切り替えるたびに互いの再利用を失わないよう指定ごとの root に配置
    /// </remarks>
    private string KeptRoot =>
        SelectionRoot(
            string.IsNullOrEmpty(Selection.SinceRef)
                ? OutputDirectory
                : Path.Combine(OutputDirectory, "since")
        );

    private string SelectionRoot(string root) =>
        Selection.GenerationKey is { } key ? Path.Combine(root, "selections", key) : root;
}

/// <summary>対象一件の置き場の取り決め</summary>
/// <param name="OutputDirectory">対象ごとの中間物を置く root</param>
/// <param name="TargetName">対象 project の名前</param>
public sealed record TargetLayout(string OutputDirectory, string TargetName)
{
    /// <summary>
    /// 判定の保存を置く root
    /// 中間物を捨てる走行でも次の走行が継承できる場所
    /// </summary>
    public string SavedDirectory { get; init; } = OutputDirectory;

    /// <summary>対象の中間物の置き場</summary>
    public string WorkDirectory => Path.Combine(OutputDirectory, "work", TargetName);

    /// <summary>変異 assembly の置き場</summary>
    public string MutatedDirectory => Path.Combine(OutputDirectory, "mutated", TargetName);

    /// <summary>worker 内のテスト実行体が成果物を書く置き場</summary>
    public string TestResultsDirectory => Path.Combine(WorkDirectory, "test-results");

    /// <summary>継承元の保存 file の置き場</summary>
    public string SnapshotPath => Path.Combine(SavedDirectory, "work", TargetName, "snapshot.json");
}
