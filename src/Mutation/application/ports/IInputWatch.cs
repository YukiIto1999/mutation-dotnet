namespace Mutation.Application;

/// <summary>走行が前提にした入力の内容の置き換わりを見分ける port</summary>
public interface IInputWatch
{
    /// <summary>捕捉したときと内容が違う入力の取得</summary>
    /// <remarks>
    /// 更新日時だけの変化・同じ内容での書き直しはいずれも置き換わりの対象外
    /// 複数の lane からの呼び出しが可能
    /// </remarks>
    /// <param name="scope">確かめる入力の範囲</param>
    /// <returns>内容が置き換わったか読めなくなった file の絶対 path(置き換わっていなければ空)</returns>
    IReadOnlyList<string> Changed(InputScope scope);
}

/// <summary>判定が前提にする入力の範囲</summary>
public enum InputScope
{
    /// <summary>
    /// テスト assembly とその実行が読み込む配備済みの file
    /// 変異 assembly を差し替えた実行の前提
    /// </summary>
    Deployed,

    /// <summary>
    /// 配備済みの file に対象とテストと参照先の project の build の入力を加えた全体
    /// 変異の生成と単体の source からの build の前提
    /// </summary>
    Everything,
}

/// <summary>
/// 置き換わる入力を持たない見張り
/// build しない対象が使う見張り
/// </summary>
public sealed class UnwatchedInputs : IInputWatch
{
    /// <summary>唯一の実体</summary>
    public static UnwatchedInputs Instance { get; } = new();

    /// <summary>外からの構築を塞ぐ構築</summary>
    private UnwatchedInputs() { }

    /// <inheritdoc />
    public IReadOnlyList<string> Changed(InputScope scope) => [];
}
