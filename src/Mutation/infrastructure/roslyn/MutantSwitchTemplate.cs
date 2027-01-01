using Mutation.Protocol;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>対象アセンブリへ注入する変異切替クラスの雛形</summary>
internal static class MutantSwitchTemplate
{
    /// <summary>
    /// 対象へ注入する切替クラスの雛形
    /// __COUNT__ を変異数で置換
    /// __ADDRESSEE__ をこの変異 assembly を宛先とする指示の末尾で置換
    /// </summary>
    /// <remarks>
    /// 被覆の観測での probe の回数は thread ごとに別の cache line の欄に数えて取り出し時に合計
    /// 欄を分ける理由は並行するテストが一つの欄を奪い合わないため
    /// </remarks>
    internal const string Source = $$"""
        namespace {{MutantSwitchSource.Namespace}}
        {
            public static class {{MutantSwitchSource.ClassName}}
            {
                private static readonly string instruction = ReadInstruction();
                private static volatile bool coverage = instruction == "{{InjectionContract.CoverageInstruction}}";
                private static volatile int active = ReadActive();
                private static long hitLimit = long.MaxValue;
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
                        throw new global::System.InvalidOperationException("{{InjectionContract.HitLimitMarker}}");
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

                public static string Instructed()
                {
                    return instruction;
                }

                private static string ReadInstruction()
                {
                    var raw = global::System.Environment.GetEnvironmentVariable("{{InjectionContract.SwitchEnvironmentVariable}}");
                    return raw != null && raw.EndsWith(__ADDRESSEE__, global::System.StringComparison.Ordinal)
                        ? raw.Substring(0, raw.Length - __ADDRESSEE__.Length)
                        : "{{InjectionContract.NoInstruction}}";
                }

                private static int ReadActive()
                {
                    int id;
                    return int.TryParse(instruction, global::System.Globalization.NumberStyles.AllowLeadingSign, global::System.Globalization.CultureInfo.InvariantCulture, out id) ? id : -1;
                }
            }
        }
        """;
}
