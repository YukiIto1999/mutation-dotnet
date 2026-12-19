

namespace Mutation.Domain;

/// <summary>初回実行で観測したテスト一件の素性</summary>
/// <param name="Index">被覆表と実行指示で使う連番</param>
/// <param name="DisplayName">テストの表示名</param>
/// <param name="BaselineMs">変異なし実行での所要時間</param>
/// <param name="BaselinePassed">変異なし実行で成功したか</param>
/// <param name="Id">報告内で一意なテストの識別子</param>
public sealed record TestCaseInfo(TestIndex Index, string DisplayName, double BaselineMs, bool BaselinePassed, string? Id = null)
{
    /// <summary>報告用に名前空間を付ける前のテスト基盤が記録した識別子</summary>
    public string? NativeId { get; init; }

    /// <summary>変異なし実行で失敗したときの種別、例外の型と message、stack trace の先頭。成功や記述のない基盤では不在</summary>
    public string? Failure { get; init; }
}
