using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一回の変異検査への入力</summary>
/// <param name="Targets">対象とテストの project の指定の列(並べた順に検査)</param>
/// <param name="Selection">変異対象の選別の指定</param>
/// <param name="Execution">実行と判定の制御</param>
/// <param name="OutputDirectory">報告と中間物を置く directory</param>
/// <param name="WithBaseline">前回実行の保存から判定を継承するか</param>
public sealed record RunRequest(
    IReadOnlyList<TargetProjects> Targets,
    MutationSelection Selection,
    ExecutionSettings Execution,
    string OutputDirectory,
    bool WithBaseline
)
{
    /// <summary>worker の要求と応答をローカルの証拠ファイルにも記録するか</summary>
    public bool RecordEvidence { get; init; }

    /// <summary>呼び出し側が回収する今回専用の中間物の置き場</summary>
    public string? ScratchDirectory { get; init; }

    /// <summary>呼び出し側が開いた明示的な再開記録</summary>
    public IRunCheckpoint? Checkpoint { get; init; }

    /// <summary>
    /// 前回の保存からの判定の継承を求めた走行かどうかを示す値
    /// strict では継承した判定の一部を実行し直して照合
    /// </summary>
    public bool InheritanceRequested =>
        Checkpoint is null && WithBaseline && !Execution.DetectionMatrix && !RecordEvidence;

    /// <summary>元のテストと外部状態を再確認しない継承の可否(明示的な review でのみ許可)</summary>
    public bool ReuseEnabled => InheritanceRequested && Execution.Mode == VerificationMode.Review;
}
