using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Mutation.Worker;

/// <summary>static field の外にある、テストが変え得る process の大域設定と書き込み先の観測</summary>
/// <remarks>
/// 環境変数、作業 directory、culture、標準出力の差し替え、time zone、trace の listener を一つの値にまとめる
/// 書き込み先はテスト assembly の directory と、CLI が専用に用意して伝えた directory の一覧の名前と大きさと更新時刻を見る
/// </remarks>
internal static class ProcessState
{
    /// <summary>CLI が専用に用意した書き込み先を伝える環境変数</summary>
    internal const string WatchedDirectoriesVariable = "MUTATION_WALK_WATCH";

    /// <summary>大域設定の値</summary>
    /// <returns>大域設定を混ぜた hash</returns>
    internal static ulong Knobs()
    {
        var hash = StateHash.Offset;
        var variables = Environment.GetEnvironmentVariables();
        foreach (var key in variables.Keys.Cast<string>().Order(StringComparer.Ordinal))
        {
            hash = StateHash.MixString(StateHash.MixString(hash, key), variables[key] as string ?? "");
        }

        hash = StateHash.MixString(hash, Environment.CurrentDirectory);
        hash = StateHash.MixString(hash, CultureInfo.CurrentCulture.Name);
        hash = StateHash.MixString(hash, CultureInfo.CurrentUICulture.Name);
        hash = StateHash.MixString(hash, CultureInfo.DefaultThreadCurrentCulture?.Name ?? "-");
        hash = StateHash.MixString(hash, CultureInfo.DefaultThreadCurrentUICulture?.Name ?? "-");
        hash = StateHash.Mix(hash, (ulong)RuntimeHelpers.GetHashCode(Console.Out));
        hash = StateHash.Mix(hash, (ulong)RuntimeHelpers.GetHashCode(Console.Error));
        hash = StateHash.MixString(hash, TimeZoneInfo.Local.Id);
        return StateHash.Mix(hash, (ulong)Trace.Listeners.Count);
    }

    /// <summary>見張る書き込み先。テスト assembly の directory と CLI が伝えた directory</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <returns>重複のない directory の列</returns>
    internal static IReadOnlyList<string> Watched(string testAssembly) =>
        (Environment.GetEnvironmentVariable(WatchedDirectoriesVariable) ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Prepend(Path.GetDirectoryName(Path.GetFullPath(testAssembly))!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>directory の下の全 file と directory の名前と大きさと更新時刻</summary>
    /// <param name="directory">見張る directory</param>
    /// <returns>一覧を混ぜた hash</returns>
    internal static ulong Listing(string directory)
    {
        var hash = StateHash.Offset;
        if (!Directory.Exists(directory))
        {
            return StateHash.Mix(hash, 0);
        }

        var entries = new DirectoryInfo(directory).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .OrderBy(entry => entry.FullName, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            hash = StateHash.Mix(StateHash.MixString(hash, entry.FullName), (ulong)entry.LastWriteTimeUtc.Ticks);
            hash = StateHash.Mix(hash, entry is FileInfo file ? (ulong)file.Length : 0);
        }

        return hash;
    }
}
