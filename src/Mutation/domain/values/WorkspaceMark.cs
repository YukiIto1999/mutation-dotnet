namespace Mutation.Domain;

/// <summary>テストの実行の直前の、基準経路の作業領域の file と directory の状態</summary>
/// <param name="Files">file と link の絶対 path ごとの大きさと更新時刻</param>
/// <param name="Directories">link でない directory の絶対 path の集合</param>
public sealed record WorkspaceMark(
    IReadOnlyDictionary<string, (long Length, DateTime Modified)> Files,
    IReadOnlySet<string> Directories
);
