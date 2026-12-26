using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Mutation.Infrastructure.Dotnet;

/// <summary>Unix domain socket の path の上限に収まる、利用者だけが開ける directory</summary>
internal static class SocketDirectory
{
    /// <summary>名前の重ならない directory の作成</summary>
    /// <remarks>一時 directory の path が長い環境では、XDG_RUNTIME_DIR、/tmp の順に代わりを探す。どれも収まらなければ一時 directory に作る</remarks>
    /// <param name="prefix">directory の名前の先頭</param>
    /// <param name="maxBytes">socket の名前を足す余白を残した、directory の path の長さの上限</param>
    /// <returns>作った directory の絶対 path</returns>
    [SuppressMessage("Minor Vulnerability", "S5443:Using publicly writable directories is security-sensitive",
        Justification = "推測できない名前の directory を、利用者だけが開ける権限で作る")]
    public static string Create(string prefix, int maxBytes)
    {
        var name = $"{prefix}-{Guid.NewGuid():N}";
        string?[] parents = [Path.GetTempPath(), Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), "/tmp"];
        var parent = parents.FirstOrDefault(parent =>
            Path.IsPathFullyQualified(parent ?? "") && Directory.Exists(parent) && Encoding.UTF8.GetByteCount(Path.Combine(parent, name)) <= maxBytes);
        var path = Path.Combine(parent ?? Path.GetTempPath(), name);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }
}
