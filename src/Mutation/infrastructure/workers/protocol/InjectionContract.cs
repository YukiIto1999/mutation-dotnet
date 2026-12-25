using System.Globalization;

namespace Mutation.Protocol;

/// <summary>注入された切替クラスと、それを載せる process の間の取り決め</summary>
/// <remarks>
/// 起動時の指示は、対象のコードが一度も動かないうちに効かせるために環境変数で渡す。環境変数は、テストが起動する子 process にも、テストが自分で読み込む別の変異 assembly にも届く。
/// 指示に対象の assembly の名前を付け、名指しされていない切替クラスと worker は従わない。変異と宛先を一つの変数に入れるので、別の走行を中で起動するテストが指示を一部だけ上書きすることもない
/// </remarks>
public static class InjectionContract
{
    /// <summary>起動時の指示を渡す環境変数の名前。値は「変異の連番か coverage」「@」「対象 assembly の単純名」の並び</summary>
    public const string SwitchEnvironmentVariable = "MUTATION_SWITCH";

    /// <summary>変異を活性化せずに到達を記録させる指示</summary>
    public const string CoverageInstruction = "coverage";

    /// <summary>指示と対象 assembly の名前の区切り</summary>
    public const string Addressee = "@";

    /// <summary>probe 上限超過を伝える例外メッセージの目印</summary>
    public const string HitLimitMarker = "MUTATION_HIT_LIMIT_EXCEEDED";

    /// <summary>到達を記録させる起動時の指示</summary>
    /// <param name="targetAssemblyName">対象 assembly の単純名</param>
    /// <returns>環境変数の値</returns>
    public static string Coverage(string targetAssemblyName) => CoverageInstruction + Addressee + targetAssemblyName;

    /// <summary>一つの変異を活性化させる起動時の指示</summary>
    /// <param name="mutantId">活性化する変異の連番。負なら全て不活性</param>
    /// <param name="targetAssemblyName">対象 assembly の単純名</param>
    /// <returns>環境変数の値</returns>
    public static string Activation(int mutantId, string targetAssemblyName) =>
        mutantId.ToString(CultureInfo.InvariantCulture) + Addressee + targetAssemblyName;

    /// <summary>起動時の指示がこの対象に活性化させた変異の読み取り</summary>
    /// <param name="instruction">環境変数の値。なければ不在</param>
    /// <param name="targetAssemblyName">対象 assembly の単純名</param>
    /// <returns>活性化した変異の連番。対照なら負。この対象への活性化の指示でなければ不在</returns>
    public static int? Activated(string? instruction, string? targetAssemblyName)
    {
        var addressee = instruction?.IndexOf(Addressee, StringComparison.Ordinal) ?? -1;
        return addressee >= 0
            && string.Equals(instruction![(addressee + Addressee.Length)..], targetAssemblyName, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(instruction[..addressee], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id)
                ? id
                : null;
    }

    /// <summary>この process の起動時の指示が、この対象に活性化させた変異の読み取り</summary>
    /// <param name="targetAssemblyName">対象 assembly の単純名</param>
    /// <returns>活性化した変異の連番。対照なら負。この対象への活性化の指示がなければ不在</returns>
    public static int? Activated(string? targetAssemblyName) =>
        Activated(Environment.GetEnvironmentVariable(SwitchEnvironmentVariable), targetAssemblyName);
}
