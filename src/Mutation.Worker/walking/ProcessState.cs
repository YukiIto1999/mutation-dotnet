using System.Diagnostics;
using System.Globalization;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;

namespace Mutation.Worker;

/// <summary>process の大域設定か書き込み先の一つの観測</summary>
/// <param name="Name">変わったときに利用者へ示す名前</param>
/// <param name="Read">今の値の hash</param>
public sealed record ProcessProbe(string Name, Func<ulong> Read);

/// <summary>static field の外にある、テストが変え得る process の大域設定と書き込み先の観測</summary>
/// <remarks>書き込み先はテスト assembly の directory と、CLI が専用に用意して伝えた一時 directory の一覧の名前と大きさと更新時刻と権限を見る</remarks>
public static class ProcessState
{
    /// <summary>CLI が専用に用意した一時 directory を伝える環境変数</summary>
    private const string WatchedDirectoryVariable = "MUTATION_WALK_WATCH";

    /// <summary>隠し file を含む、読める限りの全ての下位の directory</summary>
    private static readonly EnumerationOptions Everything = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
    };

    /// <summary>観測の列。どの採取でも同じ順に並ぶ</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <returns>大域設定、書き込み先の順の観測</returns>
    public static IReadOnlyList<ProcessProbe> Probes(string testAssembly)
    {
        var output = Path.GetDirectoryName(Path.GetFullPath(testAssembly))!;
        List<ProcessProbe> probes =
        [
            new("<environment variables>", Variables),
            new(
                "<current directory>",
                () => StateHash.MixString(StateHash.Offset, Environment.CurrentDirectory)
            ),
            new("<culture>", Cultures),
            new(
                "<console>",
                () =>
                    StateHash.Mix(
                        StateHash.Mix(StateHash.Offset, Identity(Console.Out)),
                        Identity(Console.Error)
                    )
            ),
            new("<time zone>", () => StateHash.MixString(StateHash.Offset, TimeZoneInfo.Local.Id)),
            new(
                "<trace listeners>",
                () => StateHash.Mix(StateHash.Offset, (ulong)Trace.Listeners.Count)
            ),
            new("<test output directory>", () => Listing(output)),
        ];
        if (
            Environment.GetEnvironmentVariable(WatchedDirectoryVariable) is
            { Length: > 0 } temporary
        )
        {
            probes.Add(new("<temporary directory>", () => Listing(temporary)));
        }

        return probes;
    }

    /// <summary>全ての環境変数の名前と値</summary>
    private static ulong Variables()
    {
        var hash = StateHash.Offset;
        var variables = Environment.GetEnvironmentVariables();
        foreach (var key in variables.Keys.Cast<string>().Order(StringComparer.Ordinal))
        {
            hash = StateHash.MixString(
                StateHash.MixString(hash, key),
                variables[key] as string ?? ""
            );
        }

        return hash;
    }

    /// <summary>この thread と、新しい thread の既定の culture</summary>
    private static ulong Cultures()
    {
        var hash = StateHash.MixString(StateHash.Offset, CultureInfo.CurrentCulture.Name);
        hash = StateHash.MixString(hash, CultureInfo.CurrentUICulture.Name);
        hash = StateHash.MixString(hash, CultureInfo.DefaultThreadCurrentCulture?.Name ?? "-");
        return StateHash.MixString(hash, CultureInfo.DefaultThreadCurrentUICulture?.Name ?? "-");
    }

    /// <summary>object の同一性</summary>
    private static ulong Identity(object instance) => (ulong)RuntimeHelpers.GetHashCode(instance);

    /// <summary>directory の下の全 file と directory の名前と大きさと更新時刻と権限。link は指す先を加え、中へは入らない</summary>
    /// <remarks>テストが残した link は、repository の全体や自分の祖先を指すことがある</remarks>
    private static ulong Listing(string directory)
    {
        var hash = StateHash.Offset;
        if (!Directory.Exists(directory))
        {
            return StateHash.Mix(hash, 0);
        }

        var root = new DirectoryInfo(directory);
        hash = StateHash.Mix(hash, (ulong)root.UnixFileMode);
        // 読む権限を外された directory は、中を見られなくてもその権限を見る
        var entries = new FileSystemEnumerable<FileSystemInfo>(
            directory,
            static (ref FileSystemEntry entry) => entry.ToFileSystemInfo(),
            Everything
        )
        {
            ShouldRecursePredicate = static (ref FileSystemEntry entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0,
        };
        foreach (var entry in entries.OrderBy(entry => entry.FullName, StringComparer.Ordinal))
        {
            hash = StateHash.Mix(
                StateHash.MixString(hash, entry.FullName),
                (ulong)entry.LastWriteTimeUtc.Ticks
            );
            hash = StateHash.Mix(hash, (ulong)entry.UnixFileMode);
            hash = StateHash.Mix(hash, entry is FileInfo file ? (ulong)file.Length : 0);
            hash =
                (entry.Attributes & FileAttributes.ReparsePoint) == 0
                    ? hash
                    : StateHash.MixString(hash, entry.LinkTarget ?? "");
        }

        return hash;
    }
}
