using System.Globalization;

namespace Mutation.Protocol;

/// <summary>注入された切替クラスとそれを載せる process の間の取り決め</summary>
/// <remarks>
/// 対象のコードが一度も動かないうちに効かせるために環境変数で渡す起動時の指示
/// テストが起動する子 process にもテストが自分で読み込む別の変異 assembly にも届く環境変数
/// 作るたびに新しい宛先を持つ変異 assembly
/// 切替クラスが従うのは自分の宛先の付いた指示だけ
/// assembly の名前は中で走る別の変異テストの対象と同じになり得るので宛先には不使用
/// worker は環境変数を読まずに指示を init で受領
/// 読み込んだ切替クラスが同じ指示に従ったことを確認
/// </remarks>
public static class InjectionContract
{
    /// <summary>
    /// 起動時の指示を渡す環境変数の名前
    /// 値は「指示」「@」「変異 assembly の宛先」の並び
    /// </summary>
    public const string SwitchEnvironmentVariable = "MUTATION_SWITCH";

    /// <summary>起動時の指示がなく変異を活性化せず到達も記録させない状態</summary>
    public const string NoInstruction = "";

    /// <summary>変異を活性化せずに到達を記録させる指示</summary>
    public const string CoverageInstruction = "coverage";

    /// <summary>指示と宛先の区切り</summary>
    public const string Addressee = "@";

    /// <summary>probe 上限超過を伝える例外メッセージの目印</summary>
    public const string HitLimitMarker = "MUTATION_HIT_LIMIT_EXCEEDED";

    /// <summary>一つの変異を活性化させる指示</summary>
    /// <param name="mutantId">活性化する変異の連番(負なら全て不活性)</param>
    /// <returns>起動時の指示</returns>
    public static string Activation(int mutantId) =>
        mutantId.ToString(CultureInfo.InvariantCulture);

    /// <summary>指示が活性化させる変異の読み取り</summary>
    /// <param name="instruction">起動時の指示</param>
    /// <returns>活性化する変異の連番(対照なら負・活性化の指示でなければ不在)</returns>
    public static int? Activated(string? instruction) =>
        int.TryParse(
            instruction,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out var id
        )
            ? id
            : null;
}
