using System.Globalization;

namespace Mutation.Infrastructure.Processes;

/// <summary>Linux の /proc と cgroup v2 を使った実測(使えるメモリと process 木の常駐メモリの最大)</summary>
/// <remarks>
/// どの値も読めなければ不在を返し推測で埋めない方針
/// Linux 以外と cgroup v1 だけの機では cgroup の上限を読まず読める値だけを使用
/// 常駐メモリの最大として数えるのは kernel が process ごとに残す VmHWM
/// 今の値を測ると測定の間に確保して返した分を見落とすため測る時機によって結果が変動
/// 共有のページも数えて process ごとの最大を合計
/// ただし fork の後に exec していない子については直接の親の最大を超えた分だけを加算
/// その子の VmHWM は vfork なら親と同じ address space の値で fork なら親から写した page を含む値
/// その子の分を全て足すと子を起こす途中で測った木では親の分を二重に計上
/// </remarks>
public static class HostMemory
{
    /// <summary>/proc の stat の flags のうち fork の後に exec していないことを示す bit(kernel の PF_FORKNOEXEC)</summary>
    private const long ForkedWithoutExec = 0x40;

    /// <summary>
    /// この process から今使える物理メモリ
    /// この process の cgroup とその祖先の残りと機の MemAvailable の最小
    /// </summary>
    /// <returns>使えるメモリの byte 数(どれも読めなければ不在)</returns>
    public static long? AvailableBytes() => AvailableBytes("/proc", "/sys/fs/cgroup");

    /// <summary>指定した procfs と cgroup v2 の階層で今使える物理メモリ</summary>
    internal static long? AvailableBytes(string proc, string cgroups) =>
        CgroupDirectories(proc, cgroups)
            .Select(CgroupHeadroom)
            .Append(Kibibytes(Path.Join(proc, "meminfo"), "MemAvailable"))
            .Min();

    /// <summary>process と今ある全ての子孫についてそれぞれの起動からここまでの常駐メモリの最大を足した合計</summary>
    /// <param name="processId">根の process の id</param>
    /// <returns>最大の合計の byte 数(根の process を読めなければ不在)</returns>
    public static long? TreePeakBytes(int processId) => TreePeakBytes(processId, "/proc");

    /// <summary>指定した procfs の木で複数の thread に現れた子を一度だけ数えた常駐メモリの最大の合計</summary>
    internal static long? TreePeakBytes(int processId, string proc)
    {
        if (PeakBytes(processId, proc) is not { } root)
        {
            return null;
        }

        var total = root;
        var visited = new HashSet<int>();
        var pending = new Queue<(int Id, long ParentPeak)>(
            Children(processId, proc).Select(child => (child, root))
        );
        while (pending.TryDequeue(out var child))
        {
            if (!visited.Add(child.Id))
            {
                continue;
            }

            // 最大より先に読む項目
            // 最大より後に読むと exec を済ませた子の分として足されるのは exec の直前に読んだ親の最大
            var sharesParent = IsForkedWithoutExec(child.Id, proc);
            var peak = PeakBytes(child.Id, proc) ?? 0;
            total += sharesParent ? Math.Max(0, peak - child.ParentPeak) : peak;
            foreach (var grandchild in Children(child.Id, proc))
            {
                pending.Enqueue((grandchild, peak));
            }
        }

        return total;
    }

    /// <summary>この process の cgroup と階層の根までの祖先の directory(cgroup v2 に入っていなければ空)</summary>
    private static IEnumerable<string> CgroupDirectories(string proc, string cgroups) =>
        (Read(Path.Join(proc, "self/cgroup")) ?? "")
            .Split('\n')
            .Where(line => line.StartsWith("0::/", StringComparison.Ordinal))
            .Select(line => line[4..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            .SelectMany(names =>
                Enumerable
                    .Range(0, names.Length + 1)
                    .Select(depth => Path.Join([cgroups, .. names[..depth]]))
            );

    /// <summary>
    /// cgroup 一段の上限までの残り(負にしない値)
    /// 上限の無い段と読めない段は不在
    /// </summary>
    /// <remarks>
    /// memory.high も上限の一つ
    /// 上限に数える理由は超えると kernel が確保のたびに回収を待たせ systemd-oomd が回収の待ちの長い走行を止めるため
    /// 回収できる非活性の file cache は残りに足す分
    /// 残りに足す理由は上限に近づけば kernel が先に捨てるため
    /// </remarks>
    private static long? CgroupHeadroom(string directory)
    {
        long? Bytes(string file) => Number(Read(Path.Join(directory, file)));

        if (
            new[] { Bytes("memory.max"), Bytes("memory.high") }.Min() is not { } limit
            || Bytes("memory.current") is not { } used
        )
        {
            return null;
        }

        return Math.Max(
            0,
            limit - used + (Field(Path.Join(directory, "memory.stat"), "inactive_file") ?? 0)
        );
    }

    /// <summary>
    /// process 一つの起動からここまでの常駐メモリの最大
    /// 終わった process と読めない process は不在
    /// </summary>
    private static long? PeakBytes(int processId, string proc) =>
        Kibibytes($"{proc}/{processId}/status", "VmHWM");

    /// <summary>
    /// process が fork の後にまだ exec していないかの判定
    /// stat を読めない process は exec を済ませたとみなす扱い
    /// </summary>
    /// <remarks>二番目の項目の command 名は空白と括弧を含みうるので空白で分けるのは最後の閉じ括弧より後だけ</remarks>
    private static bool IsForkedWithoutExec(int processId, string proc)
    {
        var stat = Read($"{proc}/{processId}/stat") ?? "";
        var flags = stat[(stat.LastIndexOf(')') + 1)..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ElementAtOrDefault(6);
        return ((Number(flags) ?? 0) & ForkedWithoutExec) != 0;
    }

    /// <summary>/proc の file に kB で書かれた一項目の byte 数(項目が無ければ不在)</summary>
    private static long? Kibibytes(string path, string name) => Field(path, name) * 1024;

    /// <summary>
    /// `名前 数` か `名前: 数 単位` の行が並ぶ file の一項目の数
    /// 無い項目は不在
    /// </summary>
    private static long? Field(string path, string name) =>
        (Read(path) ?? "")
            .Split('\n')
            .Select(line => line.Split([':', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length > 1 && parts[0] == name)
            .Select(parts => Number(parts[1]))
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
            if (Read(Path.Join(task, "children")) is not { } children)
                continue;
            foreach (var id in children.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (
                    int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var child)
                )
                {
                    yield return child;
                }
            }
        }
    }

    /// <summary>整数一つの読み取り(`max` などの数でない値は不在)</summary>
    private static long? Number(string? text) =>
        long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>file 全体の読み取り(無いか読めなければ不在)</summary>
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
