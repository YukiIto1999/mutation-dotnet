using Mutation.Infrastructure.Processes;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>この process が属する cgroup の全ての段と機について残りを比べて最小の値を今使えるメモリとする検査</summary>
/// <remarks>どれか一段でも数え落とすと残りより多くの worker を起こして cgroup の上限で走行ごと止められる結果</remarks>
public sealed class HostMemoryAvailableFacts
{
    /// <summary>cgroup v1 の行と二段の cgroup v2 の行を並べた /proc/self/cgroup</summary>
    private const string Unified = "12:memory:/legacy\n0::/user.slice/run.scope\n";

    /// <summary>1 MiB が使える /proc/meminfo</summary>
    private const string OneMebibyte = "MemTotal:       2048 kB\nMemAvailable:    1024 kB\n";

    /// <summary>Linux では置き場を指定しなくてもこの機の使えるメモリを読めること</summary>
    /// <remarks>読めないまま不在を返すと worker の数にメモリによる制限なし</remarks>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_available_memory_of_this_machine_is_readable_on_linux() =>
        await Assert
            .That(HostMemory.AvailableBytes() is not null)
            .IsEqualTo(OperatingSystem.IsLinux());

    /// <summary>最も残りの少ない段か機の残りを返し回収できる cache を足して上限の無い段と読めない値を数えないこと</summary>
    /// <param name="membership">/proc/self/cgroup の内容(不在なら file は未配置)</param>
    /// <param name="meminfo">/proc/meminfo の内容(不在なら file は未配置)</param>
    /// <param name="levels">
    /// `段 上限 使用量 回収できる cache` を `;` で区切った cgroup の階層
    /// 上限は `memory.max` か `memory.max/memory.high`
    /// `-` は根
    /// </param>
    /// <param name="expected">使えるメモリの byte 数(測れなければ不在)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(
        Unified,
        OneMebibyte,
        "user.slice/run.scope 1000 900 50;user.slice 9000 900 0",
        150L
    )]
    [Arguments(Unified, OneMebibyte, "user.slice/run.scope max 900 0;user.slice 1000 900 0", 100L)]
    [Arguments(Unified, OneMebibyte, "user.slice/run.scope 9000 900 0;- 1000 700 0", 300L)]
    [Arguments(Unified, OneMebibyte, "user.slice/run.scope 100 900 50", 0L)]
    [Arguments(
        Unified,
        OneMebibyte,
        "user.slice/run.scope max 900 0;user.slice 9000/1000 900 20",
        120L
    )]
    [Arguments(Unified, OneMebibyte, "user.slice/run.scope 1000/9000 900 0", 100L)]
    [Arguments(Unified, OneMebibyte, "user.slice/run.scope max/1000 900 0", 100L)]
    [Arguments(Unified, OneMebibyte, "user.slice/run.scope 9000000 900 0", 1024L * 1024)]
    [Arguments(
        Unified,
        OneMebibyte,
        "user.slice/other.scope 1000 900 0;legacy 1000 900 0",
        1024L * 1024
    )]
    [Arguments(Unified, "MemTotal: 2048 kB\n", "user.slice/run.scope 1000 900 0", 100L)]
    [Arguments(Unified, "MemTotal: 2048 kB\n", "user.slice/run.scope max 900 0", null)]
    [Arguments("0::/\n", null, "- 1000 900 0", 100L)]
    [Arguments("12:memory:/legacy\n", OneMebibyte, "legacy 1000 900 0;- 1000 900 0", 1024L * 1024)]
    [Arguments(null, null, "- 1000 900 0", null)]
    public async Task The_available_memory_is_the_tightest_reading(
        string? membership,
        string? meminfo,
        string levels,
        long? expected
    )
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var proc = root.CreateSubdirectory("proc");
            var cgroups = root.CreateSubdirectory("cgroup");
            if (membership is not null)
                await File.WriteAllTextAsync(
                    Path.Join(proc.CreateSubdirectory("self").FullName, "cgroup"),
                    membership
                );
            if (meminfo is not null)
                await File.WriteAllTextAsync(Path.Join(proc.FullName, "meminfo"), meminfo);
            foreach (var level in levels.Split(';').Select(level => level.Split(' ')))
            {
                var directory =
                    level[0] == "-"
                        ? cgroups.FullName
                        : cgroups.CreateSubdirectory(level[0]).FullName;
                var limits = level[1].Split('/');
                await File.WriteAllTextAsync(Path.Join(directory, "memory.max"), $"{limits[0]}\n");
                await File.WriteAllTextAsync(
                    Path.Join(directory, "memory.high"),
                    $"{(limits.Length > 1 ? limits[1] : "max")}\n"
                );
                await File.WriteAllTextAsync(
                    Path.Join(directory, "memory.current"),
                    $"{level[2]}\n"
                );
                await File.WriteAllTextAsync(
                    Path.Join(directory, "memory.stat"),
                    $"anon 800\ninactive_file {level[3]}\n"
                );
            }

            await Assert
                .That(HostMemory.AvailableBytes(proc.FullName, cgroups.FullName))
                .IsEqualTo(expected);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
