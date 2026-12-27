using System.Globalization;

namespace Mutation.Infrastructure.Processes;

/// <summary>Linux の /proc と cgroup v2 からの、使えるメモリと process 木の常駐メモリの最大の実測</summary>
/// <remarks>
/// どの値も読めなければ不在を返し、推測で埋めない。Linux 以外と cgroup v1 だけの機では、cgroup の上限を読まず、読める値だけを使う
/// 常駐メモリの最大は、kernel が process ごとに残す VmHWM を数える。今の値を測ると、測定の間に確保して返した分を見落とし、結果が測る時機で変わる
/// 共有のページも数え、process ごとの最大を足すので、木の使用量を少なく見積もらない
/// </remarks>
public static class HostMemory
{
    /// <summary>cgroup v2 の階層の根</summary>
    private const string CgroupRoot = "/sys/fs/cgroup";

    /// <summary>この process から今使える物理メモリ。この process の cgroup とその祖先の残りと、機の MemAvailable の最小</summary>
    /// <returns>使えるメモリの byte 数。どれも読めなければ不在</returns>
    public static long? AvailableBytes() =>
        CgroupDirectories().Select(CgroupHeadroom).Append(MemAvailable(Read("/proc/meminfo"))).Min();

    /// <summary>process と今ある全ての子孫の、それぞれの起動からここまでの常駐メモリの最大の合計</summary>
    /// <param name="processId">根の process の id</param>
    /// <returns>最大の合計の byte 数。根の process を読めなければ不在</returns>
    public static long? TreePeakBytes(int processId) => TreePeakBytes(processId, "/proc");

    /// <summary>指定した procfs の木で、複数の thread に現れた子を一度だけ数えた、常駐メモリの最大の合計</summary>
    internal static long? TreePeakBytes(int processId, string proc)
    {
        if (PeakBytes(processId, proc) is not { } total)
        {
            return null;
        }

        var visited = new HashSet<int> { processId };
        var pending = new Queue<int>(Children(processId, proc));
        while (pending.TryDequeue(out var child))
        {
            if (!visited.Add(child))
            {
                continue;
            }

            total += PeakBytes(child, proc) ?? 0;
            foreach (var grandchild in Children(child, proc))
            {
                pending.Enqueue(grandchild);
            }
        }

        return total;
    }

    /// <summary>cgroup 一段の、上限までの残り。上限の無い段と読めない段は不在</summary>
    /// <remarks>回収できる非活性の file cache は残りに足す。上限に近づけば kernel が先に捨てるため</remarks>
    /// <param name="max">memory.max の内容</param>
    /// <param name="current">memory.current の内容</param>
    /// <param name="stat">memory.stat の内容</param>
    /// <returns>上限までの残りの byte 数。負にはしない</returns>
    public static long? Headroom(string? max, string? current, string? stat)
    {
        if (!TryLong(max, out var limit) || !TryLong(current, out var used))
        {
            return null;
        }

        var reclaimable = Field(stat, "inactive_file") ?? 0;
        return Math.Max(0, limit - used + reclaimable);
    }

    /// <summary>/proc/meminfo の MemAvailable</summary>
    /// <param name="meminfo">/proc/meminfo の内容</param>
    /// <returns>byte 数。項目が無ければ不在</returns>
    public static long? MemAvailable(string? meminfo) => KibibyteField(meminfo, "MemAvailable");

    /// <summary>/proc/self/cgroup の cgroup v2 の行からの、この process の cgroup の階層内の path</summary>
    /// <param name="selfCgroup">/proc/self/cgroup の内容</param>
    /// <returns>`/` から始まる階層内の path。v2 の行が無ければ不在</returns>
    public static string? UnifiedPath(string? selfCgroup) =>
        selfCgroup?
            .Split('\n')
            .Where(line => line.StartsWith("0::", StringComparison.Ordinal))
            .Select(line => line[3..].Trim())
            .FirstOrDefault(path => path.StartsWith('/'));

    /// <summary>この process の cgroup から根までの directory</summary>
    private static IEnumerable<string> CgroupDirectories()
    {
        if (UnifiedPath(Read("/proc/self/cgroup")) is not { } path)
        {
            yield break;
        }

        var directory = Path.Join(CgroupRoot, path).TrimEnd('/');
        while (directory.Length >= CgroupRoot.Length && directory.StartsWith(CgroupRoot, StringComparison.Ordinal))
        {
            yield return directory;
            if (directory == CgroupRoot)
            {
                yield break;
            }

            directory = Path.GetDirectoryName(directory) ?? CgroupRoot;
        }
    }

    /// <summary>cgroup の directory 一つの上限までの残り</summary>
    private static long? CgroupHeadroom(string directory) =>
        Headroom(
            Read(Path.Join(directory, "memory.max")),
            Read(Path.Join(directory, "memory.current")),
            Read(Path.Join(directory, "memory.stat"))
        );

    /// <summary>process 一つの起動からここまでの常駐メモリの最大。終わった process と読めない process は不在</summary>
    private static long? PeakBytes(int processId, string proc) => KibibyteField(Read($"{proc}/{processId}/status"), "VmHWM");

    /// <summary>`名前: 数 kB` の行が並ぶ /proc の file の一項目の byte 数。項目が無ければ不在</summary>
    private static long? KibibyteField(string? text, string name) =>
        text?
            .Split('\n')
            .Select(line => line.Split(':', 2))
            .Where(pair => pair.Length == 2 && pair[0] == name)
            .Select(pair => pair[1].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(parts => parts.Length == 2 && parts[1] == "kB" && TryLong(parts[0], out var kib) ? kib * 1024 : (long?)null)
            .FirstOrDefault();

    /// <summary>process の全 thread の直接の子 process の id</summary>
    private static IEnumerable<int> Children(int processId, string proc)
    {
        string[] tasks;
        try
        {
            tasks = Directory.GetDirectories($"{proc}/{processId}/task");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var task in tasks)
        {
            if (Read(Path.Join(task, "children")) is not { } children) continue;
            foreach (var id in children.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var child) && child > 0)
                {
                    yield return child;
                }
            }
        }
    }

    /// <summary>memory.stat の一項目</summary>
    private static long? Field(string? stat, string name) =>
        stat?
            .Split('\n')
            .Select(line => line.Split(' ', 2))
            .Where(pair => pair.Length == 2 && pair[0] == name)
            .Select(pair => TryLong(pair[1], out var value) ? value : (long?)null)
            .FirstOrDefault();

    /// <summary>整数一つの読み取り。`max` などの数でない値は失敗</summary>
    private static bool TryLong(string? text, out long value) =>
        long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    /// <summary>file 全体の読み取り。無いか読めなければ不在</summary>
    private static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
