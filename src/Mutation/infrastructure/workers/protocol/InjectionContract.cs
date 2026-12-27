using System.Globalization;

namespace Mutation.Protocol;

/// <summary>注入された切替クラスと、それを載せる process の間の取り決め</summary>
/// <remarks>
/// 起動時の指示は、対象のコードが一度も動かないうちに効かせるために環境変数で渡す。環境変数は、テストが起動する子 process にも、テストが自分で読み込む別の変異 assembly にも届く。
/// 変異 assembly は作るたびに新しい宛先を持ち、切替クラスは自分の宛先の付いた指示だけに従う。assembly の名前は、中で走る別の変異テストの対象と同じになり得るので、宛先に使わない。
/// worker は環境変数を読まず、指示を init で受け取り、読み込んだ切替クラスが同じ指示に従ったことを確かめる
/// </remarks>
public static class InjectionContract
{
    /// <summary>起動時の指示を渡す環境変数の名前。値は「指示」「@」「変異 assembly の宛先」の並び</summary>
    public const string SwitchEnvironmentVariable = "MUTATION_SWITCH";

    /// <summary>変異を活性化せず到達も記録させない、起動時の指示がない状態</summary>
    public const string NoInstruction = "";

    /// <summary>変異を活性化せずに到達を記録させる指示</summary>
    public const string CoverageInstruction = "coverage";

    /// <summary>指示と宛先の区切り</summary>
    public const string Addressee = "@";

    /// <summary>probe 上限超過を伝える例外メッセージの目印</summary>
    public const string HitLimitMarker = "MUTATION_HIT_LIMIT_EXCEEDED";

    /// <summary>一つの変異を活性化させる指示</summary>
    /// <param name="mutantId">活性化する変異の連番。負なら全て不活性</param>
    /// <returns>起動時の指示</returns>
    public static string Activation(int mutantId) =>
        mutantId.ToString(CultureInfo.InvariantCulture);

    /// <summary>指示が活性化させる変異の読み取り</summary>
    /// <param name="instruction">起動時の指示</param>
    /// <returns>活性化する変異の連番。対照なら負。活性化の指示でなければ不在</returns>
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
