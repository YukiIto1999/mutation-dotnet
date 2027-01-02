namespace Mutation.Application;

/// <summary>テストのコードが書いた場所の除去</summary>
/// <remarks>
/// 変異したテストは途中で失敗するか殺されるので権限を外した directory や外を指す link を残す可能性
/// <see cref="Directory.Delete(string, bool)"/> は権限を外された directory で失敗するのでテストが書ける場所はここで除去
/// </remarks>
public static class TestLeftovers
{
    /// <summary>
    /// path にあるものの除去(種類は不問)
    /// directory の権限が外されていても消し link は辿らずに link だけを除去
    /// </summary>
    /// <param name="path">消すものの絶対 path(何も無くても可)</param>
    public static void Discard(string path)
    {
        if (Entry(path) is { } entry)
        {
            Discard(entry);
        }
    }

    /// <summary>path にあるものを種類を問わず除去する試み</summary>
    /// <param name="path">消すものの絶対 path(何も無くても可)</param>
    /// <returns>消せなかった理由(消せたか何も無ければ不在)</returns>
    public static string? TryDiscard(string path)
    {
        try
        {
            Discard(path);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // テストの残した process が書き続けている場合と別の利用者の file が置かれている場合
            return error.Message;
        }
    }

    /// <summary>一つのものの除去(種類は不問で先に消されたものは除去済みの扱い)</summary>
    /// <param name="entry">消すもの</param>
    internal static void Discard(FileSystemInfo entry)
    {
        try
        {
            if (entry is DirectoryInfo { LinkTarget: null } directory)
            {
                if (!OperatingSystem.IsWindows())
                {
                    // 今の権限を読まない設定(先に消された directory の権限として返るのは設定できない値)
                    directory.UnixFileMode =
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                }

                foreach (var inner in directory.EnumerateFileSystemInfos())
                {
                    Discard(inner);
                }
            }

            entry.Delete();
        }
        catch (Exception gone) when (gone is FileNotFoundException or DirectoryNotFoundException)
        {
            // 並行する片付けかテストの残した process が先に消したもの
        }
    }

    /// <summary>path にあるもの(指す先の無い link も検出)</summary>
    /// <param name="path">調べる絶対 path</param>
    /// <returns>あるもの(何も無ければ不在)</returns>
    internal static FileSystemInfo? Entry(string path)
    {
        if (Directory.Exists(path))
        {
            return new DirectoryInfo(path);
        }

        var file = new FileInfo(path);
        return file.Exists || file.LinkTarget is not null ? file : null;
    }
}
