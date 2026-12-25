

namespace Mutation.Domain;

/// <summary>schemata コンパイルの成果</summary>
/// <param name="Mutants">採番済みの全変異</param>
/// <param name="CompileErrorIds">rollback で無効化された変異の連番</param>
/// <param name="Assembly">書き出した変異 assembly。単体ソースだけの対象と emit 失敗時は不在</param>
/// <param name="MutateMs">候補収集と採番の所要時間</param>
/// <param name="CompileMs">書換と emit と rollback の所要時間</param>
public sealed record MutatedArtifact(
    IReadOnlyList<Mutant> Mutants,
    IReadOnlySet<MutantId> CompileErrorIds,
    MutatedAssembly? Assembly,
    double MutateMs,
    double CompileMs
)
{
    /// <summary>変異 assembly に織り込めず、単体で source と利用側をビルドする候補</summary>
    public IReadOnlyList<Mutant> SourceOnly { get; init; } = [];

    /// <summary>単体ソースで再検査する候補の有無</summary>
    internal bool RequiresSourceReplay => SourceOnly.Count != 0 || CompileErrorIds.Count != 0;

    /// <summary>高速経路の emit に失敗した理由。単体ソースだけで emit が不要な場合は不在</summary>
    public string? SchemataFailure { get; init; }
}

/// <summary>全ての変異を織り込んだ assembly</summary>
/// <param name="Path">書き出した file の path</param>
/// <param name="SwitchAddress">起動時の指示がこの assembly を名指しする宛先。作るたびに変わる</param>
public sealed record MutatedAssembly(string Path, string SwitchAddress);
