namespace Mutation.Domain;

/// <summary>変異の判定をどこまで厳密に確かめるか</summary>
/// <remarks>
/// strict は、元のテストとの比較で言えることだけを判定にする。変異ごとに事前活性化した新規 host で、発見した全テストを発見の順に実行し、被覆の推定で実行を省かず、別の起動の判定を継承しない
/// review は、基準実行の被覆で実行するテストを選び、常駐の host を変異の間で使い回す。どこを先に見るかを早く答える部分検査で、その判定を strict の score と同じ系列に混ぜない
/// </remarks>
public enum VerificationMode
{
    /// <summary>一変異一新規 host、全テスト、発見順の厳密な検査。既定</summary>
    Strict,

    /// <summary>被覆に導かれた選択と常駐 host を使う、利用者が明示して選ぶ部分検査</summary>
    Review,
}
