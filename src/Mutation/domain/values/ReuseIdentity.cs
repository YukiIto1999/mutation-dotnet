using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>前回の判定を再利用してよいかを見分けるための対象一件の入力の同一性</summary>
/// <param name="Closure">
/// 対象の compile とテストの実行に使う入力の閉包の同一性
/// 変異の集合を絞る差分の行を含まない同一性
/// 閉包の同一性が一致する場合に限り変異 assembly で得た判定の変異ごとの継承を許可
/// </param>
/// <param name="Fingerprint">
/// 閉包の同一性に対象のソースごとの変わった行の範囲を加えた全体の指紋
/// 全体の指紋が一致する場合に限り全体の再構築を許可
/// </param>
/// <param name="Replay">
/// 閉包の同一性にテストと参照先の project の入力と compile の引数を加えた同一性
/// 単体の source での検査ではこれらの project も build し直すためこの同一性が一致する場合に限りその検査の判定の継承と走行の再開を許可
/// 入力を全て確かめられなければ確かめられなかった入力
/// </param>
/// <param name="Run">
/// 閉包のうち走行の全対象で共通の部分の同一性
/// 継承できなかった理由を分けて伝えるためだけに使う同一性
/// </param>
public sealed record ReuseIdentity(
    string Closure,
    string Fingerprint,
    Result<string, UnverifiedInput> Replay,
    string? Run = null
);
