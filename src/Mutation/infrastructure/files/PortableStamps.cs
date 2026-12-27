using Mutation.Domain;

namespace Mutation.Infrastructure;

/// <summary>.NET の API だけでの file の状態の取得。inode を調べられないので、更新日時を戻した同じ長さの書き換えは見分けられない</summary>
internal static class PortableStamps
{
    /// <inheritdoc cref="FileStamps.Of" />
    public static FileStamp Of(string path) =>
        Read(() =>
        {
            var file = new FileInfo(path);
            return file.LinkTarget is null
                ? file
                : file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo;
        });

    /// <inheritdoc cref="FileStamps.OfEntry" />
    public static FileStamp OfEntry(FileSystemInfo entry) => Read(() => entry);

    /// <summary>file か link の状態</summary>
    /// <param name="find">状態を求める file か link。file でなければ不在</param>
    /// <returns>link の指す先を添えた状態。link の指す先が循環するなど、読めなければ Missing</returns>
    private static FileStamp Read(Func<FileSystemInfo?> find)
    {
        try
        {
            if (find() is not { } entry || (!entry.Exists && entry.LinkTarget is null))
            {
                return FileStamp.Missing;
            }

            var length = entry is FileInfo { LinkTarget: null } file ? file.Length : 0;
            return new FileStamp(
                length,
                entry.LastWriteTimeUtc,
                entry.LastWriteTimeUtc,
                0,
                entry.LinkTarget
            );
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return FileStamp.Missing;
        }
    }
}
