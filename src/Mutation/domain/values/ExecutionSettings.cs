namespace Mutation.Domain;

/// <summary>実行と判定の制御</summary>
/// <param name="Concurrency">同時に走らせる worker 数</param>
/// <param name="ValidateSurvivors">生存した変異を新規 process で再検証するか</param>
/// <param name="ExcludeStatic">
/// static 初期化でしか実行されない変異を対象外にするかの指定
/// strict では source 上の static 初期化文脈にある変異だけを外し被覆の観測では外さない指定
/// </param>
/// <param name="DetectionMatrix">前回の判定を継承せず変異ごとに被覆する全テストを実行する全失敗の記録の指定</param>
/// <param name="Mode">判定の厳密さ(既定は strict)</param>
/// <param name="PriorKillersFirst">
/// review で変異を被覆するテストの先頭へ前回の保存が記す検出テストを回す指定
/// テストの順序を変えるので利用者がテストの間に順序の依存も共有の状態もないと表明したときだけ使用
/// この表明は engine による確認の対象外
/// strict ではこの指定を拒否
/// </param>
/// <exception cref="ArgumentException">定義のない Mode のときか review でない Mode で PriorKillersFirst を求めたときに送出</exception>
public sealed record ExecutionSettings(
    int Concurrency,
    bool ValidateSurvivors,
    bool ExcludeStatic,
    bool DetectionMatrix,
    VerificationMode Mode = VerificationMode.Strict,
    bool PriorKillersFirst = false
)
{
    /// <summary>判定の厳密さ</summary>
    public VerificationMode Mode { get; } =
        Enum.IsDefined(Mode)
            ? Mode
            : throw new ArgumentException($"未定義の判定の厳密さ {Mode}", nameof(Mode));

    /// <summary>
    /// review で前回の検出テストを先頭へ回すかの指定
    /// 利用者がテストの独立を表明した指定
    /// </summary>
    public bool PriorKillersFirst { get; } =
        !PriorKillersFirst || Mode == VerificationMode.Review
            ? PriorKillersFirst
            : throw new ArgumentException(
                "前回の検出テストを先に回す指定は review でだけ使える",
                nameof(PriorKillersFirst)
            );

    /// <summary>strict で同時に検査する変異の数(既定は 1)</summary>
    /// <remarks>
    /// 値を上げたときに並べる証明付き共有実行の worker と新規 process の検査
    /// テストがプロセスの外の資源 (固定のファイル・ポート・DB) を共有しないと利用者が表明したときだけの使用
    /// 利用者のこの表明は engine の確認対象外
    /// </remarks>
    public int StrictConcurrency
    {
        get;
        init =>
            field =
                value >= 1
                    ? value
                    : throw new ArgumentException(
                        "strict の同時検査数は 1 以上",
                        nameof(StrictConcurrency)
                    );
    } = 1;

    /// <summary>
    /// 基準実行に使う worker 数
    /// strict は発見の順を一つの host で保つため 1
    /// </summary>
    public int BaselineConcurrency => Mode == VerificationMode.Strict ? 1 : Concurrency;

    /// <summary>実行で判定した変異を全名簿を逆の順に並べた新規 process で判定し直し判定が揺れた変異を未判定にするかの指定</summary>
    public bool Recheck { get; init; }

    /// <summary>単体の source の判定で作業領域から省く Git の無視対象の宣言</summary>
    /// <remarks>判定の根拠にする入力を変えるので再利用の同一性に含める宣言</remarks>
    public IgnoredOmissions OmittedIgnored { get; init; } = IgnoredOmissions.None;

    /// <summary>判定に使う名簿から除くテストの trait の条件</summary>
    /// <remarks>判定の根拠にするテストを変えるので再利用の同一性に含める条件</remarks>
    public TestTraitExclusion ExcludedTestTraits { get; init; } = TestTraitExclusion.None;

    /// <summary>判定を左右する検査の方式を表し再利用の同一性へ畳む名前</summary>
    /// <remarks>方式の違う走行の判定を互いに継承しないよう同一性の入力に含める名前</remarks>
    public string Policy =>
        (Mode, PriorKillersFirst) switch
        {
            (VerificationMode.Strict, _) => "strict",
            (_, true) => "review+prior-killers-first",
            _ => "review",
        } + (Recheck ? "+recheck" : "");
}
