using System.Globalization;

namespace Mutation.Domain;

/// <summary>変異の下のテストに許す常駐メモリの上限の決め方</summary>
/// <remarks>
/// 際限なく確保する変異は期限が来る前に機のメモリを使い切り同時に走る他の実行と利用者の process まで巻き込むもの
/// 上限は実行時間の予算と同じく変異のない実行の実測から決める値
/// 元のテストを走らせる機に固有の定数は利用者に求めない方針
/// 常駐メモリの上限を決めるのに runtime の heap の上限を使わない理由
/// その上限が GC の振る舞いと例外の経路を変えて変異のない実行と違う条件でテストを走らせることになるため
/// </remarks>
public static class MemoryJudgement
{
    /// <summary>変異のない実行の常駐メモリの最大に掛ける倍率</summary>
    private const long LimitFactor = 2;

    /// <summary>
    /// 小さなテストにも許す余裕
    /// GC の時機と並列の重なりによる揺れを吸収する余裕
    /// </summary>
    private const long LimitFloorBytes = 1L << 30;

    /// <summary>変異の実行に許す常駐メモリ(変異のない実行の実測から算出)</summary>
    /// <param name="peakBytes">変異のない全テストの実行での常駐メモリの最大(測れなければ不在)</param>
    /// <returns>
    /// これを超えたら無限の確保を疑う上限
    /// 実測がなければ不在で上限を課さない扱い
    /// </returns>
    public static long? Limit(long? peakBytes) => peakBytes * LimitFactor + LimitFloorBytes;

    /// <summary>変異の再実行に許す常駐メモリ(測り直した対照から算出)</summary>
    /// <param name="limitBytes">最初の実行の上限(課していなければ不在)</param>
    /// <param name="controlPeakBytes">変異のない同じテスト列で測り直した常駐メモリの最大(測れなければ不在)</param>
    /// <returns>最初の上限より小さくしない上限</returns>
    public static long? Relimit(long? limitBytes, long? controlPeakBytes) =>
        limitBytes is null ? null : Peak(limitBytes, Limit(controlPeakBytes));

    /// <summary>二つの実測の大きい方(片方しか測れていなければその値)</summary>
    /// <param name="first">一方の常駐メモリの最大(測れなければ不在)</param>
    /// <param name="second">他方の常駐メモリの最大(測れなければ不在)</param>
    /// <returns>大きい方(どちらも測れていなければ不在)</returns>
    public static long? Peak(long? first, long? second) =>
        first > second || second is null ? first : second;

    /// <summary>上限の超過について報告に載せる記述</summary>
    /// <param name="limitBytes">超えた上限</param>
    /// <returns>上限を MiB で示す文</returns>
    public static string Describe(long limitBytes) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"the test process used more than {limitBytes >> 20} MiB of memory"
        );
}
