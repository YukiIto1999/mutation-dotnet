namespace Mutation.Domain;

/// <summary>入力の閉包のうち走行の間は全ての対象に共通する部分</summary>
/// <param name="Digest">engine と compiler と worker の実体と runtime の版・実行環境・設定の要約から求めた hash</param>
/// <param name="OwnedDirectory">
/// engine 自身が成果物を書く directory の絶対 path
/// test の directory の中にあっても書き込み先は test の閉包から除外
/// </param>
public sealed record RunClosure(string Digest, string OwnedDirectory);
