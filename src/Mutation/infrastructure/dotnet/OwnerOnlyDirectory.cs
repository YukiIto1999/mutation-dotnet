namespace Mutation.Infrastructure.Dotnet;

/// <summary>利用者だけが開ける directory の作成</summary>
internal static class OwnerOnlyDirectory
{
    /// <summary>まだ無い directory を利用者だけが開ける権限で作成する処理(Windows では親の権限を継承)</summary>
    /// <param name="path">作る directory の path(無い祖先は既定の権限で作成)</param>
    public static void Create(string path)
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
