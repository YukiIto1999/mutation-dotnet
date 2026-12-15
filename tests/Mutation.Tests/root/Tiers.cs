namespace Mutation.Tests;

/// <summary>検証の段を分けるテストの分類</summary>
/// <remarks>`verify` は分類の無いテストだけを、`verify-push` は Medium も走らせる</remarks>
public static class Tiers
{
    /// <summary>git の作業木と実際の SDK の build を使い、一件で数十秒かかるテスト</summary>
    public const string Medium = "Medium";
}
