namespace Mutation.Domain;

/// <summary>実行時間の期限を超えた変異を、検出に数えてよいかを決める時間の計算</summary>
/// <remarks>
/// Stryker.NET(timeout-ratio と additional-timeout)、StrykerJS(timeoutFactor と timeoutMS)、PIT(timeoutFactor と timeoutConstant)は
/// 倍率と定数で固定の期限を作り、超過をそのまま timeout とする
/// 忙しい機への手当ては人が定数を大きくすることだけで、超過が無限走行か競合による遅れかは分けない
/// ここでは同じ形の期限を最初の関門にし、超えた変異だけ、変異のない同じテスト列を今の機で走らせて所要時間を測り直す
/// 測り直した所要時間から予算を作り直して変異をもう一度走らせ、それも超えたときだけ timeout の検出にする
/// 変異のないテスト列が終わらなければ、超過を検出と言える根拠がないので未判定にする
/// Why not: 固定の予算に収まるまで待って測り直す形は、予算の側が今の機に合わないときに待ちだけを変異の数だけ重ねる
/// </remarks>
public static class TimeoutJudgement
{
    /// <summary>変異のない対照に許す、変異の予算に対する倍率。予算は基準の所要時間の二倍なので、基準の十倍の遅れまで測れる</summary>
    private const double ControlFactor = 5;

    /// <summary>短いテスト列の対照にも許す長さ。他の走行の負荷で数分止まった process も測り終える</summary>
    private const double ControlFloorMs = 300_000;

    /// <summary>変異のない対照の実行を打ち切る期限。対照は終わるはずの実行で、所要時間を測るために変異の予算より長く待つ</summary>
    /// <param name="budgetMs">変異一件の実行時間予算</param>
    /// <returns>これを超えたら測れなかったとする長さ</returns>
    public static double ControlCeiling(double budgetMs) =>
        Math.Max(budgetMs * ControlFactor, ControlFloorMs);

    /// <summary>今の機で測り直した対照の所要時間からの、変異の再実行の予算</summary>
    /// <param name="budgetMs">最初に超えた予算</param>
    /// <param name="controlMs">変異のない同じテスト列の、測り直した所要時間</param>
    /// <returns>最初の予算より短くしない予算</returns>
    public static double Rebudget(double budgetMs, double controlMs) =>
        Math.Max(budgetMs, MutantScheduler.TimeBudget(controlMs));
}
