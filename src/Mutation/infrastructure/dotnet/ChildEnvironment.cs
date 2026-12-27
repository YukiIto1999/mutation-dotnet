using System.Collections.Frozen;
using System.Diagnostics;

namespace Mutation.Infrastructure.Dotnet;

/// <summary>build とテストを動かす子 process へ渡す環境変数の、親の環境からの調整</summary>
internal static class ChildEnvironment
{
    /// <summary>起動した session、端末、shell の一回分だけを名指す環境変数の名前</summary>
    /// <remarks>
    /// 同じ command でも起動のたびに値が変わるので、子へ渡せばテストから見える入力が毎回変わり、前回の判定を継承できない。
    /// 働きを持つ socket や directory を指す変数は、渡さないと動かないテストがあり得るので入れない
    /// </remarks>
    private static readonly FrozenSet<string> LaunchIdentifiers = FrozenSet.ToFrozenSet(
        [
            // systemd の unit と scope
            "INVOCATION_ID",
            "JOURNAL_STREAM",
            "MEMORY_PRESSURE_WATCH",
            "MEMORY_PRESSURE_WRITE",
            "SYSTEMD_EXEC_PID",
            // login と SSH の接続
            "SSH_CLIENT",
            "SSH_CONNECTION",
            "SSH_TTY",
            "XDG_SESSION_ID",
            // 端末の window と pane
            "TERM_SESSION_ID",
            "TMUX_PANE",
            "WINDOWID",
            "WT_SESSION",
            // shell
            "OLDPWD",
            "SHLVL",
            "_",
        ],
        StringComparer.Ordinal
    );

    /// <summary>子 process へ渡さない環境変数か。判定の再利用の同一性にも入れない</summary>
    /// <param name="name">環境変数の名前</param>
    public static bool Withholds(string name) => LaunchIdentifiers.Contains(name);

    /// <summary>子 process とその子孫が受け継ぐ環境の調整</summary>
    /// <remarks>
    /// 起動ごとに変わる識別子を除き、診断の socket と debugger の pipe を作らせない。
    /// SIGKILL で止めた .NET の process は $TMPDIR の dotnet-diagnostic-* と clr-debug-pipe-* を消さずに残す。
    /// 親の環境が診断の値を決めていればそれに従うため、debugger や dotnet-trace で調べる走行ではその変数を設定して起動する
    /// </remarks>
    /// <param name="start">子 process の起動情報</param>
    public static void Prepare(ProcessStartInfo start)
    {
        foreach (var name in LaunchIdentifiers)
        {
            start.Environment.Remove(name);
        }

        start.Environment.TryAdd("DOTNET_EnableDiagnostics_IPC", "0");
        start.Environment.TryAdd("DOTNET_EnableDiagnostics_Debugger", "0");
    }
}
