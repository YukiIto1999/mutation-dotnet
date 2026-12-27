using Mutation.Domain;

namespace Mutation.Infrastructure;

/// <summary>file の状態の、内容を読まない取得</summary>
/// <remarks>.NET の file の API は inode の変更日時を返さないので、Linux では statx を直接呼ぶ。statx を持たない古い libc では、他の OS と同じに .NET の API だけで求める</remarks>
internal static class FileStamps
{
    /// <summary>path の指す先の file の状態。link はたどる</summary>
    /// <param name="path">file の絶対 path</param>
    /// <returns>指す先の状態。読めなければ Missing</returns>
    public static FileStamp Of(string path) =>
        StatXStamps.Available ? StatXStamps.Of(path) : PortableStamps.Of(path);

    /// <summary>file か link 自身の状態。link はたどらない</summary>
    /// <param name="entry">列挙で得た file か link</param>
    /// <returns>entry の状態。読めなければ Missing</returns>
    public static FileStamp OfEntry(FileSystemInfo entry) =>
        StatXStamps.Available ? StatXStamps.OfEntry(entry) : PortableStamps.OfEntry(entry);

    /// <summary>path の指す先が、読み取りで内容の決まる通常の file でないときの種類。link はたどる</summary>
    /// <remarks>名前付き pipe は、書き手がいなければ開くだけで止まるので、開く前に見分ける</remarks>
    /// <param name="path">file の絶対 path</param>
    /// <returns>fifo、socket、device のどれか。通常の file か directory か、状態を読めないか、種類を調べられない OS では不在</returns>
    public static string? SpecialKind(string path) =>
        StatXStamps.Available ? StatXStamps.SpecialKind(path) : null;
}
