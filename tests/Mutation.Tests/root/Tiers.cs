namespace Mutation.Tests;

/// <summary>検証の段を分けるテストの分類</summary>
/// <remarks>
/// `verify` が走らせるのは分類の無いテストだけ
/// `verify-push` では Medium も走行対象
/// </remarks>
public static class Tiers
{
    /// <summary>git の作業木と実際の SDK の build を使い一件で数十秒かかるテスト</summary>
    public const string Medium = "Medium";
}
