using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Mutation.Infrastructure.Dotnet;

/// <summary>Unix domain socket の path の上限に収まる、利用者だけが開ける directory</summary>
internal static class SocketDirectory
{
    /// <summary>名前の重ならない directory の作成</summary>
    /// <remarks>一時 directory の path が長い環境では、XDG_RUNTIME_DIR、/tmp、利用者の local の data の directory の順に代わりを探す</remarks>
    /// <param name="prefix">directory の名前の先頭</param>
    /// <param name="maxBytes">socket の名前を足す余白を残した、directory の path の長さの上限</param>
    /// <returns>作った directory の絶対 path</returns>
    /// <exception cref="IOException">上限に収まる置き場が無い</exception>
    [SuppressMessage(
        "Minor Vulnerability",
        "S5443:Using publicly writable directories is security-sensitive",
        Justification = "推測できない名前の directory を、利用者だけが開ける権限で作る"
    )]
    public static string Create(string prefix, int maxBytes) =>
        Create(
            prefix,
            maxBytes,
            [
                Path.GetTempPath(),
                Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
                "/tmp",
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ]
        );

    /// <summary>上限に収まり作成できる最初の置き場への、名前の重ならない directory の作成</summary>
    /// <param name="prefix">directory の名前の先頭</param>
    /// <param name="maxBytes">作る directory の path の長さの上限</param>
    /// <param name="parents">優先する順の置き場。不在、相対 path、存在しない directory、作成を断られた directory は飛ばす</param>
    /// <returns>作った directory の絶対 path</returns>
    /// <exception cref="IOException">上限に収まり作成できる置き場が無い</exception>
    internal static string Create(string prefix, int maxBytes, IReadOnlyList<string?> parents)
    {
        var name = $"{prefix}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}";
        Exception? refusal = null;
        foreach (
            var path in parents
                .OfType<string>()
                .Where(parent => Path.IsPathFullyQualified(parent) && Directory.Exists(parent))
                .Select(parent => Path.Combine(parent, name))
                .Where(path => Encoding.UTF8.GetByteCount(path) <= maxBytes)
        )
        {
            try
            {
                CreateOwned(path);
                return path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                refusal = error;
            }
        }

        throw new IOException(
            $"Unix domain socket の path の上限 ({maxBytes} byte) に収まる directory を作れない: {string.Join(", ", parents)}",
            refusal
        );
    }

    /// <summary>利用者だけが開ける directory の作成</summary>
    private static void CreateOwned(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }
}
