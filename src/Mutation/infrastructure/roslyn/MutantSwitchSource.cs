using Mutation.Protocol;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>対象アセンブリへ注入する変異切替クラスのソースの生成</summary>
public static class MutantSwitchSource
{
    /// <summary>注入するクラスの名前空間</summary>
    public const string Namespace = "MutationInjected";

    /// <summary>注入するクラスの型名</summary>
    public const string ClassName = "MutantSwitch";

    /// <summary>活性化する変異の連番を渡す環境変数の名前</summary>
    public const string ActiveEnvironmentVariable = InjectionContract.ActiveEnvironmentVariable;

    /// <summary>probe 呼び出し回数の上限を渡す環境変数の名前</summary>
    public const string HitLimitEnvironmentVariable = InjectionContract.HitLimitEnvironmentVariable;

    /// <summary>被覆収集で起動することを伝える環境変数の名前</summary>
    public const string CoverageEnvironmentVariable = InjectionContract.CoverageEnvironmentVariable;

    /// <summary>probe 上限超過を伝える例外メッセージの目印</summary>
    public const string HitLimitMarker = InjectionContract.HitLimitMarker;

    /// <summary>schemata から呼ぶ活性判定の完全修飾名</summary>
    public const string IsActiveInvocation = Namespace + "." + ClassName + ".IsActive";

    /// <summary>static 初期化子の値の評価の前に呼ぶ、初期化文脈へ入る呼び出しの完全修飾名</summary>
    public const string OpenStaticInvocation = Namespace + "." + ClassName + ".OpenStatic";

    /// <summary>static 初期化子の値を受け取って初期化文脈から出る呼び出しの完全修飾名</summary>
    public const string CloseStaticInvocation = Namespace + "." + ClassName + ".CloseStatic";

    /// <summary>static 初期化文脈へ入る呼び出しの完全修飾名</summary>
    public const string EnterStaticInvocation = Namespace + "." + ClassName + ".EnterStatic";

    /// <summary>static 初期化文脈から出る呼び出しの完全修飾名</summary>
    public const string ExitStaticInvocation = Namespace + "." + ClassName + ".ExitStatic";

    /// <summary>変異数に合わせた切替クラスのソースの生成</summary>
    /// <param name="mutantCount">被覆記録表の大きさを決める変異の総数</param>
    /// <param name="aggregateCoverageOnly">テスト別の通過回数と初期化区間を区別しない到達観測の指定</param>
    /// <returns>対象コンパイルへ追加する C# ソース</returns>
    public static string Render(int mutantCount, bool aggregateCoverageOnly = false) =>
        Template.Replace("__COUNT__", mutantCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__COVERAGE_OBSERVER__", aggregateCoverageOnly ? "" :
                "private static volatile global::System.Action<int, bool> observer; public static void ObserveHits(global::System.Action<int, bool> value) { observer = value; }", StringComparison.Ordinal)
            .Replace("__COVERAGE_PROBE__", aggregateCoverageOnly ? "Mark(hits, id);" :
                "var observe = observer; if (observe != null) observe(id, staticDepth > 0); else { Mark(staticDepth > 0 ? staticHits : hits, id); global::System.Threading.Interlocked.Increment(ref probeCounts[(global::System.Environment.CurrentManagedThreadId & (ProbeStripes - 1)) * ProbeStride]); }", StringComparison.Ordinal);

    /// <summary>対象へ注入する切替クラスの雛形。__COUNT__ を変異数で置く</summary>
    /// <remarks>
    /// 被覆の観測の probe の回数は thread ごとに別の cache line の欄へ数え、取り出しで合計する。並行するテストが一つの欄を奪い合わないため
    /// </remarks>
    private const string Template = $$"""
        namespace {{Namespace}}
        {
            public static class {{ClassName}}
            {
                private static volatile bool coverage =
                    global::System.Environment.GetEnvironmentVariable("{{CoverageEnvironmentVariable}}") == "1";
                private static volatile int active = (int)ReadInt("{{ActiveEnvironmentVariable}}", -1);
                private static long hitLimit = ReadInt("{{HitLimitEnvironmentVariable}}", long.MaxValue);
                private const int ProbeStripes = 64;
                private const int ProbeStride = 16;
                private static long hitCount;
                private static readonly long[] probeCounts = new long[ProbeStripes * ProbeStride];
                private static int hitLimitTripped;
                private static int reached;
                private static readonly int[] hits = new int[(__COUNT__ + 31L) / 32];
                private static readonly int[] staticHits = new int[(__COUNT__ + 31L) / 32];
                __COVERAGE_OBSERVER__

                [global::System.ThreadStatic]
                private static int staticDepth;

                public static bool IsActive(int id)
                {
                    if (coverage)
                    {
                        __COVERAGE_PROBE__
                        return false;
                    }

                    if (active < 0)
                    {
                        return false;
                    }

                    if (hitLimit != long.MaxValue && global::System.Threading.Interlocked.Increment(ref hitCount) > hitLimit)
                    {
                        global::System.Threading.Volatile.Write(ref hitLimitTripped, 1);
                        throw new global::System.InvalidOperationException("{{HitLimitMarker}}");
                    }

                    if (active != id)
                    {
                        return false;
                    }

                    global::System.Threading.Volatile.Write(ref reached, 1);
                    return true;
                }

                public static void EnterStatic()
                {
                    staticDepth++;
                }

                public static void ExitStatic()
                {
                    staticDepth--;
                }

                public static bool OpenStatic()
                {
                    staticDepth++;
                    return true;
                }

                public static T CloseStatic<T>(bool opened, T value)
                {
                    staticDepth--;
                    return value;
                }

                public static void Activate(int id, long limit)
                {
                    coverage = false;
                    hitLimit = limit;
                    hitCount = 0;
                    ClearProbeCounts();
                    hitLimitTripped = 0;
                    reached = 0;
                    active = id;
                }

                public static bool TakeReached()
                {
                    return global::System.Threading.Interlocked.Exchange(ref reached, 0) != 0;
                }

                public static void StartCoverage()
                {
                    active = -1;
                    coverage = true;
                }

                public static bool TakeHitLimitTripped()
                {
                    return global::System.Threading.Interlocked.Exchange(ref hitLimitTripped, 0) != 0;
                }

                public static long TakeHitCount()
                {
                    var total = global::System.Threading.Interlocked.Exchange(ref hitCount, 0);
                    for (var i = 0; i < probeCounts.Length; i += ProbeStride)
                    {
                        total += global::System.Threading.Interlocked.Exchange(ref probeCounts[i], 0);
                    }

                    return total;
                }

                public static int MutantCount()
                {
                    return __COUNT__;
                }

                private static void ClearProbeCounts()
                {
                    for (var i = 0; i < probeCounts.Length; i += ProbeStride)
                    {
                        global::System.Threading.Volatile.Write(ref probeCounts[i], 0);
                    }
                }

                public static int[] DrainHits()
                {
                    return Drain(hits);
                }

                public static int[] DrainStaticHits()
                {
                    return Drain(staticHits);
                }

                private static void Mark(int[] table, int id)
                {
                    var slot = id >> 5;
                    var mask = 1 << (id & 31);
                    var value = global::System.Threading.Volatile.Read(ref table[slot]);
                    while ((value & mask) == 0)
                    {
                        var seen = global::System.Threading.Interlocked.CompareExchange(ref table[slot], value | mask, value);
                        if (seen == value) return;
                        value = seen;
                    }
                }

                private static int[] Drain(int[] table)
                {
                    var drained = new global::System.Collections.Generic.List<int>();
                    for (var i = 0; i < table.Length; i++)
                    {
                        if (global::System.Threading.Volatile.Read(ref table[i]) == 0) continue;
                        var word = unchecked((uint)global::System.Threading.Interlocked.Exchange(ref table[i], 0));
                        for (var bit = 0; word != 0; bit++, word >>= 1)
                        {
                            if ((word & 1) != 0) drained.Add((i << 5) + bit);
                        }
                    }

                    return drained.ToArray();
                }

                private static long ReadInt(string name, long fallback)
                {
                    var raw = global::System.Environment.GetEnvironmentVariable(name);
                    return long.TryParse(raw, out var value) ? value : fallback;
                }
            }
        }
        """;
}
