namespace Mutation.Worker;

/// <summary>証明付き共有実行の照合の基準</summary>
/// <remarks>
/// 不活性の実行では実行後の状態を次の基準に設定
/// 変異の実行では対象とテストの状態が基準に戻ったかの確認
/// 第三者の library の状態の変化は変異の実行でも次の基準に取り込み
/// 取り込んだ変化を証明でどう扱うかは応答を受けた側の決定
/// </remarks>
/// <param name="create">最初の照合で指紋の採り方を作る関数</param>
internal sealed class WalkState(Func<StateFingerprint> create)
{
    /// <summary>指紋の採り方</summary>
    private StateFingerprint? fingerprint;

    /// <summary>照合の基準</summary>
    private RootHash[] reference = [];

    /// <summary>基準を採ってから process の状態が変わっていないか</summary>
    internal bool Fresh { get; private set; }

    /// <summary>今の状態を基準にする処理</summary>
    internal void Capture()
    {
        reference = Fingerprint().Take();
        Fresh = true;
    }

    /// <summary>不活性の実行の後で基準からの変化を返して今の状態を次の基準にする処理</summary>
    /// <returns>基準からの変化</returns>
    internal StateDelta Advance()
    {
        var before = reference;
        Capture();
        return Fingerprint().Compare(before, reference);
    }

    /// <summary>
    /// 変異の実行の後で基準に戻ったかの照合
    /// 対象とテストの状態が戻らなければ基準は失効
    /// </summary>
    /// <returns>基準からの変化</returns>
    internal StateDelta Compare()
    {
        var delta = Advance();
        Fresh = delta.Program.Count == 0;
        return delta;
    }

    /// <summary>照合しない実行の後の基準の失効</summary>
    internal void Invalidate() => Fresh = false;

    /// <summary>指紋の採り方(最初の呼び出しで作成)</summary>
    private StateFingerprint Fingerprint() => fingerprint ??= create();
}
