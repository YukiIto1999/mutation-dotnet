namespace Mutation.Infrastructure.Roslyn;

/// <summary>検査した単体編集の実行経路</summary>
internal enum SourceRoute
{
    /// <summary>schemata で実行してよい場合</summary>
    Schemata,

    /// <summary>通常の build を通るかも生成物が元と同じかも言えず SDK ビルドで確かめる場合</summary>
    Build,

    /// <summary>compiler か analyzer の診断が通常の build を失敗させる場合</summary>
    Rejected,
}
