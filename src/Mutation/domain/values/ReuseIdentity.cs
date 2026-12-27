using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>前回の判定を再利用してよいかを見分ける、対象一件の入力の同一性</summary>
/// <param name="Closure">対象の compile とテストの実行の入力の閉包の同一性。変異の集合を絞る差分の行を含まない。変異 assembly で得た判定の、変異ごとの継承はこれが一致するときだけ許す</param>
/// <param name="Fingerprint">閉包の同一性に、対象のソースごとの変わった行の範囲を加えた全体の指紋。全体の再構築はこれが一致するときだけ許す</param>
/// <param name="Replay">閉包の同一性に、テストと参照先の project の入力と compile の引数を加えた同一性。単体の source での検査は、これらの project も build し直すので、その判定の継承と走行の再開はこれが一致するときだけ許す。入力を全て確かめられなければ、確かめられなかった入力</param>
/// <param name="Run">閉包のうち、走行の全対象で共通の部分の同一性。継承できなかった理由を分けて伝えるためだけに使う</param>
public sealed record ReuseIdentity(
    string Closure,
    string Fingerprint,
    Result<string, UnverifiedInput> Replay,
    string? Run = null
);
