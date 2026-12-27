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
    /// <summary>この process から今使える物理メモリ。この process の cgroup とその祖先の残りと、機の MemAvailable の最小</summary>
    /// <returns>使えるメモリの byte 数。どれも読めなければ不在</returns>
    public static long? AvailableBytes() => AvailableBytes("/proc", "/sys/fs/cgroup");

    /// <summary>指定した procfs と cgroup v2 の階層での、今使える物理メモリ</summary>
    internal static long? AvailableBytes(string proc, string cgroups) =>
        CgroupDirectories(proc, cgroups).Select(CgroupHeadroom).Append(KibibyteField(Read(Path.Join(proc, "meminfo")), "MemAvailable")).Min();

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

    /// <summary>この process の cgroup と、階層の根までの祖先の directory。cgroup v2 に入っていなければ空</summary>
    private static IEnumerable<string> CgroupDirectories(string proc, string cgroups) =>
        (Read(Path.Join(proc, "self/cgroup")) ?? "")
            .Split('\n')
            .Where(line => line.StartsWith("0::/", StringComparison.Ordinal))
            .Select(line => line[4..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            .SelectMany(names => Enumerable.Range(0, names.Length + 1).Select(depth => Path.Join([cgroups, .. names[..depth]])));

    /// <summary>cgroup 一段の、上限までの残り。負にはしない。上限の無い段と読めない段は不在</summary>
    /// <remarks>回収できる非活性の file cache は残りに足す。上限に近づけば kernel が先に捨てるため</remarks>
    private static long? CgroupHeadroom(string directory)
    {
        if (!TryLong(Read(Path.Join(directory, "memory.max")), out var limit) || !TryLong(Read(Path.Join(directory, "memory.current")), out var used))
        {
            return null;
        }

        var reclaimable = Field(Read(Path.Join(directory, "memory.stat")), "inactive_file") ?? 0;
        return Math.Max(0, limit - used + reclaimable);
    }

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
