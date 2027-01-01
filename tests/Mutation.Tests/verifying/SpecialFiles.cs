using System.Diagnostics;
using System.Net.Sockets;

namespace Mutation.Tests;

/// <summary>読み取りで決まる内容を持たない entry の作成</summary>
internal static class SpecialFiles
{
    /// <summary>socket・名前付き pipe・指す先の無い link のどれかの作成</summary>
    /// <param name="kind">socket か fifo(それ以外は link の指す先の名前)</param>
    /// <param name="path">作る entry の絶対 path</param>
    /// <returns>破棄で entry を消す後始末</returns>
    public static IDisposable Create(string kind, string path)
    {
        var entry = new Entry(path);
        switch (kind)
        {
            case "socket":
                entry.Bind();
                break;
            case "fifo":
                using (var command = Process.Start("/bin/sh", ["-c", "mkfifo \"$0\"", path]))
                {
                    command.WaitForExit();
                }

                break;
            default:
                File.CreateSymbolicLink(path, kind);
                break;
        }

        return entry;
    }

    /// <summary>作った entry の所有</summary>
    /// <param name="path">entry の絶対 path</param>
    private sealed class Entry(string path) : IDisposable
    {
        /// <summary>
        /// path に結び付けた socket
        /// 閉じると .NET が entry を消すので使う間は開いたまま
        /// </summary>
        private readonly Socket socket = new(
            AddressFamily.Unix,
            SocketType.Stream,
            ProtocolType.Unspecified
        );

        /// <summary>socket の entry の作成</summary>
        public void Bind() => socket.Bind(new UnixDomainSocketEndPoint(path));

        /// <inheritdoc />
        public void Dispose()
        {
            socket.Dispose();
            File.Delete(path);
        }
    }
}
