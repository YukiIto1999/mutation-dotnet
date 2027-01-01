using Mutation.Domain;

namespace Mutation.Infrastructure;

/// <summary>内容を読まずに行う file の状態の取得</summary>
/// <remarks>
/// .NET の file の API は inode の変更日時を返さないので Linux では statx を直接呼び出し
/// statx を持たない古い libc では他の OS と同じく .NET の API だけで取得
/// </remarks>
internal static class FileStamps
{
    /// <summary>path の指す先の file の状態(link をたどって取得)</summary>
    /// <param name="path">file の絶対 path</param>
    /// <returns>指す先の状態(読めなければ Missing)</returns>
    public static FileStamp Of(string path) =>
        StatXStamps.Available ? StatXStamps.Of(path) : PortableStamps.Of(path);

    /// <summary>file か link 自身の状態(link をたどらずに取得)</summary>
    /// <param name="entry">列挙で得た file か link</param>
    /// <returns>entry の状態(読めなければ Missing)</returns>
    public static FileStamp OfEntry(FileSystemInfo entry) =>
        StatXStamps.Available ? StatXStamps.OfEntry(entry) : PortableStamps.OfEntry(entry);

    /// <summary>path の指す先が読み取りで内容の決まる通常の file でないときの種類(link をたどって取得)</summary>
    /// <remarks>書き手がいなければ開くだけで止まるので開く前に見分ける名前付き pipe</remarks>
    /// <param name="path">file の絶対 path</param>
    /// <returns>
    /// fifo・socket・device のどれか
    /// 通常の file か directory の場合か状態を読めない場合か種類を調べられない OS の場合は不在
    /// </returns>
    public static string? SpecialKind(string path) =>
        StatXStamps.Available ? StatXStamps.SpecialKind(path) : null;
}
