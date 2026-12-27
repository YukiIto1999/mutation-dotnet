namespace Mutation.Domain;

/// <summary>判定の再利用の同一性へ含める、変異の集合と判定を左右する設定</summary>
/// <remarks>同時実行数のように判定を変えない設定と、前回の保存を読むかの指定は含めない</remarks>
/// <param name="Selection">変異対象の選別</param>
/// <param name="ValidateSurvivors">生存した変異を新規 process で再検証するか</param>
/// <param name="ExcludeStatic">static 初期化でしか実行されない変異を対象外にするか</param>
/// <param name="Policy">検査の方式の名前。strict と review、テストの順序を変える指定の有無で変わる</param>
public sealed record ReuseSettings(
    MutationSelection Selection,
    bool ValidateSurvivors,
    bool ExcludeStatic,
    string Policy
)
{
    /// <summary>単体の source の判定で利用者が省略を宣言した無視対象の、正規化した glob の列</summary>
    public IReadOnlyList<string> OmittedIgnored { get; init; } = [];

    /// <summary>判定に使う名簿から除くテストの trait の、正規化した条件の列</summary>
    public IReadOnlyList<string> ExcludedTestTraits { get; init; } = [];
}
