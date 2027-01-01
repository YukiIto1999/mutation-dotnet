using Microsoft.CodeAnalysis.CSharp;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>対象アセンブリへ注入する変異切替クラスのソースの生成</summary>
public static class MutantSwitchSource
{
    /// <summary>注入するクラスの名前空間</summary>
    public const string Namespace = "MutationInjected";

    /// <summary>注入するクラスの型名</summary>
    public const string ClassName = "MutantSwitch";

    /// <summary>schemata から呼ぶ活性判定の完全修飾名</summary>
    public const string IsActiveInvocation = Namespace + "." + ClassName + ".IsActive";

    /// <summary>初期化文脈へ入るための呼び出しの完全修飾名(static 初期化子の値の評価前に実行)</summary>
    public const string OpenStaticInvocation = Namespace + "." + ClassName + ".OpenStatic";

    /// <summary>static 初期化子の値を受け取って初期化文脈から出る method の名前</summary>
    public const string CloseStaticMethod = "CloseStatic";

    /// <summary>static 初期化文脈へ入る呼び出しの完全修飾名</summary>
    public const string EnterStaticInvocation = Namespace + "." + ClassName + ".EnterStatic";

    /// <summary>static 初期化文脈から出る呼び出しの完全修飾名</summary>
    public const string ExitStaticInvocation = Namespace + "." + ClassName + ".ExitStatic";

    /// <summary>変異数に合わせた切替クラスのソースの生成</summary>
    /// <param name="mutantCount">被覆記録表の大きさを決める変異の総数</param>
    /// <param name="address">
    /// この変異 assembly だけの宛先
    /// 起動時の指示に従うのはその指示がこの宛先を指定したときだけ
    /// </param>
    /// <param name="aggregateCoverageOnly">テスト別の通過回数と初期化区間を区別しない到達観測の指定</param>
    /// <returns>対象コンパイルへ追加する C# ソース</returns>
    public static string Render(
        int mutantCount,
        string address,
        bool aggregateCoverageOnly = false
    ) =>
        MutantSwitchTemplate
            .Source.Replace(
                "__COUNT__",
                mutantCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                StringComparison.Ordinal
            )
            .Replace(
                "__ADDRESSEE__",
                SymbolDisplay.FormatLiteral(InjectionContract.Addressee + address, quote: true),
                StringComparison.Ordinal
            )
            .Replace(
                "__COVERAGE_OBSERVER__",
                aggregateCoverageOnly
                    ? ""
                    : "private static volatile global::System.Action<int, bool> observer; public static void ObserveHits(global::System.Action<int, bool> value) { observer = value; }",
                StringComparison.Ordinal
            )
            .Replace(
                "__COVERAGE_PROBE__",
                aggregateCoverageOnly
                    ? "Mark(hits, id);"
                    : "var observe = observer; if (observe != null) observe(id, staticDepth > 0); else { Mark(staticDepth > 0 ? staticHits : hits, id); global::System.Threading.Interlocked.Increment(ref probeCounts[(global::System.Environment.CurrentManagedThreadId & (ProbeStripes - 1)) * ProbeStride]); }",
                StringComparison.Ordinal
            );
}
