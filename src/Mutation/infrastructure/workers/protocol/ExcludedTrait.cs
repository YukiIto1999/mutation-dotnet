namespace Mutation.Protocol;

/// <summary>発見したテストを名簿から除く trait の条件一つ</summary>
/// <remarks>key と value は大文字と小文字を区別して一致させる</remarks>
/// <param name="Key">一致させる trait の key</param>
/// <param name="Value">一致させる trait の value。不在なら key だけで一致させる</param>
public sealed record ExcludedTrait(string Key, string? Value = null);
