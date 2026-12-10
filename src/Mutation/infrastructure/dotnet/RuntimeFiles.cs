using System.Diagnostics;

namespace Mutation.Infrastructure.Dotnet;

/// <summary>期限や取り消しで殺し得る .NET の子 process が一時 directory に残す file の抑止</summary>
internal static class RuntimeFiles
{
    /// <summary>子 process とその子孫に、診断の socket と debugger の pipe を作らせない環境の設定</summary>
    /// <remarks>
    /// SIGKILL で止めた .NET の process は $TMPDIR の dotnet-diagnostic-* と clr-debug-pipe-* を消さずに残す。
    /// 親の環境が値を決めていればそれに従うため、debugger や dotnet-trace で調べる走行ではその変数を設定して起動する
    /// </remarks>
    /// <param name="start">子 process の起動情報</param>
    public static void Suppress(ProcessStartInfo start)
    {
        start.Environment.TryAdd("DOTNET_EnableDiagnostics_IPC", "0");
        start.Environment.TryAdd("DOTNET_EnableDiagnostics_Debugger", "0");
    }
}
