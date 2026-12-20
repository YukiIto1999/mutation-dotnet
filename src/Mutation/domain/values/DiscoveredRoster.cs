namespace Mutation.Domain;

/// <summary>テストを実行せずに発見した名簿</summary>
/// <param name="Ids">発見順のテストの UID</param>
/// <param name="Excluded">trait の除外の条件に一致して名簿から除いたテストの件数</param>
public sealed record DiscoveredRoster(IReadOnlyList<string> Ids, int Excluded);
