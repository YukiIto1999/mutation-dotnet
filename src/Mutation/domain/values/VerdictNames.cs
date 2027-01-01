namespace Mutation.Domain;

/// <summary>確定結果と Stryker 互換の状態名との相互変換</summary>
public static class VerdictNames
{
    /// <summary>Stryker の mutation-report が使う状態名</summary>
    /// <param name="verdict">変異の確定結果</param>
    /// <returns>互換 schema の status 値</returns>
    public static string For(MutantVerdict verdict) =>
        verdict switch
        {
            MutantVerdict.Killed => "Killed",
            MutantVerdict.Survived => "Survived",
            MutantVerdict.TimedOut => "Timeout",
            MutantVerdict.NoCoverage => "NoCoverage",
            MutantVerdict.CompileError => "CompileError",
            MutantVerdict.Ignored => "Ignored",
            MutantVerdict.Unjudged => "Pending",
        };

    /// <summary>
    /// 保存された状態名からの確定結果の復元
    /// Pending は実行に至らなかった未判定
    /// 未知の名前は Ignored への縮退
    /// </summary>
    /// <param name="status">保存されていた status 値</param>
    /// <param name="killerTest">Killed のときの検出テストの識別子</param>
    /// <param name="killerName">
    /// 変異で増えた検出テストの表示名(Killed のとき)
    /// 元の名簿にあるテストなら不在
    /// </param>
    /// <param name="detail">CompileError のときの診断か Timeout のときに超えた上限の記述(残っていなければ不在)</param>
    /// <returns>状態名に対応する確定結果</returns>
    public static MutantVerdict Restore(
        string status,
        string? killerTest,
        string? killerName = null,
        string? detail = null
    ) =>
        status switch
        {
            "Killed" => new MutantVerdict.Killed(killerTest ?? "(baseline)")
            {
                KillerName = killerName,
            },
            "Survived" => new MutantVerdict.Survived(),
            "Timeout" => new MutantVerdict.TimedOut(detail),
            "NoCoverage" => new MutantVerdict.NoCoverage(),
            "CompileError" => new MutantVerdict.CompileError(detail),
            "Pending" => new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()),
            _ => new MutantVerdict.Ignored(),
        };

    /// <summary>確定結果の説明(状態名と共に保存)</summary>
    /// <param name="verdict">変異の確定結果</param>
    /// <returns><see cref="Restore"/> が同じ結果に戻すのに要る説明(無ければ不在)</returns>
    public static string? Detail(MutantVerdict verdict) =>
        verdict switch
        {
            MutantVerdict.CompileError rejected => rejected.Detail,
            MutantVerdict.TimedOut exceeded => exceeded.Detail,
            _ => null,
        };
}
