namespace Mutation.Domain;

/// <summary>変異の判定をどこまで厳密に確かめるか</summary>
/// <remarks>
/// strict は元のテストとの比較で言えることだけを判定にする方式
/// 発見した全テストを変異ごとに事前活性化した新規 host で発見の順に実行し被覆の推定で実行を省かず別の起動の判定を継承しない方式
/// review は基準実行の被覆で実行するテストを選び常駐の host を変異の間で使い回す方式
/// どこを先に見るかを早く答える部分検査でその判定を strict の score と同じ系列に混ぜない方式
/// </remarks>
public enum VerificationMode
{
    /// <summary>一変異一新規 host・全テスト・発見順の厳密な検査(既定)</summary>
    Strict,

    /// <summary>利用者が明示して選ぶ部分検査(被覆に導かれた選択と常駐 host を使用)</summary>
    Review,
}
