namespace Mutation.Domain;

/// <summary>テスト実行直前の基準経路の作業領域にある file と directory の状態</summary>
/// <param name="Files">file と link の絶対 path ごとに link をたどらずに得る状態</param>
/// <param name="Directories">link でない directory の絶対 path の集合</param>
public sealed record WorkspaceMark(
    IReadOnlyDictionary<string, FileStamp> Files,
    IReadOnlySet<string> Directories
);
