namespace Mutation.Domain;

/// <summary>実行時間の期限を超えた変異を検出に数えてよいかを決める時間の計算</summary>
/// <remarks>
/// Stryker.NET(timeout-ratio と additional-timeout)は倍率と定数で固定の期限を作り超過をそのまま timeout とする方式
/// StrykerJS(timeoutFactor と timeoutMS)と PIT(timeoutFactor と timeoutConstant)も同じ方式
/// 忙しい機への手当ては人が定数を大きくすることだけ
/// 超過が無限走行か競合による遅れかの区別なし
/// ここでは同じ形の期限を最初の関門にし超えた変異だけ変異のない同じテスト列を今の機で走らせて所要時間を測り直す手順
/// 測り直した所要時間から予算を作り直して変異をもう一度走らせそれも超えたときだけ timeout の検出
/// 変異のないテスト列が終わらなければ超過を検出と言える根拠がないので未判定
/// Why not: 固定の予算に収まるまで待って測り直す形は予算の側が今の機に合わないときに待ちだけを変異の数だけ重ねる形
/// </remarks>
public static class TimeoutJudgement
{
    /// <summary>
    /// 変異のない対照に許す時間を変異の予算に対する倍率で表した値
    /// 予算は基準の所要時間の二倍なので基準の十倍の遅れまで測定可能
    /// </summary>
    private const double ControlFactor = 5;

    /// <summary>
    /// 短いテスト列の対照にも許す長さ
    /// 他の走行の負荷で数分止まった process も測り終える長さ
    /// </summary>
    private const double ControlFloorMs = 300_000;

    /// <summary>
    /// 変異のない対照の実行を打ち切る期限
    /// 対照は終わるはずの実行であり所要時間を測るために変異の予算より長く待つ対象
    /// </summary>
    /// <param name="budgetMs">変異一件の実行時間予算</param>
    /// <returns>これを超えたら測れなかったとする長さ</returns>
    public static double ControlCeiling(double budgetMs) =>
        Math.Max(budgetMs * ControlFactor, ControlFloorMs);

    /// <summary>今の機で測り直した対照の所要時間から求める変異の再実行の予算</summary>
    /// <param name="budgetMs">最初に超えた予算</param>
    /// <param name="controlMs">変異のない同じテスト列で測り直した所要時間</param>
    /// <returns>最初の予算より短くしない予算</returns>
    public static double Rebudget(double budgetMs, double controlMs) =>
        Math.Max(budgetMs, MutantScheduler.TimeBudget(controlMs));
}
