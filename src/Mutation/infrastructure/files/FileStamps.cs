using System.Runtime.InteropServices;
using Mutation.Domain;

namespace Mutation.Infrastructure;

/// <summary>file の状態の、内容を読まない取得</summary>
/// <remarks>.NET の file の API は inode の変更日時を返さないので、Linux では statx を直接呼ぶ。statx を持たない古い libc では、他の OS と同じに .NET の API だけで求める</remarks>
internal static class FileStamps
{
    /// <summary>statx を呼べるか</summary>
    private static readonly bool HasStatX =
        OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc", out var libc) && NativeLibrary.TryGetExport(libc, "statx", out _);

    /// <summary>path の指す先の file の状態。link はたどる</summary>
    /// <param name="path">file の絶対 path</param>
    /// <returns>指す先の状態。読めなければ Missing</returns>
    public static FileStamp Of(string path)
    {
        if (HasStatX)
        {
            return Linux.Read(path, Linux.Follow);
        }

        var file = new FileInfo(path);
        var target = file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true);
        return target is FileInfo { Exists: true } found ? Portable(found) : FileStamp.Missing;
    }

    /// <summary>file か link 自身の状態。link はたどらない</summary>
    /// <param name="entry">列挙で得た file か link</param>
    /// <returns>entry の状態。読めなければ Missing</returns>
    public static FileStamp OfEntry(FileSystemInfo entry) =>
        HasStatX ? Linux.Read(entry.FullName, Linux.NoFollow) with { LinkTarget = entry.LinkTarget } : Portable(entry);

    /// <summary>inode を調べられない環境での状態</summary>
    private static FileStamp Portable(FileSystemInfo entry) =>
        new(entry is FileInfo { LinkTarget: null } file ? file.Length : 0, entry.LastWriteTimeUtc, entry.LastWriteTimeUtc, 0, entry.LinkTarget);

    /// <summary>Linux の statx の呼び出し</summary>
    private static class Linux
    {
        /// <summary>path を現在の directory から解決する指定</summary>
        private const int CurrentDirectory = -100;

        /// <summary>link の指す先を調べる指定</summary>
        public const int Follow = 0;

        /// <summary>link 自身を調べる指定</summary>
        public const int NoFollow = 0x100;

        /// <summary>長さ、日時、inode を含む基本の項目を求める指定</summary>
        private const uint BasicFields = 0x7ff;

        /// <summary>kernel が書く構造体の大きさ</summary>
        private const int RecordSize = 256;

        /// <summary>file の状態の取得</summary>
        /// <param name="path">file の絶対 path</param>
        /// <param name="link">link の扱いの指定</param>
        /// <returns>link の指す先を持たない状態。読めなければ Missing</returns>
        public static FileStamp Read(string path, int link)
        {
            Span<byte> record = stackalloc byte[RecordSize];
            return StatX(CurrentDirectory, path, link, BasicFields, ref MemoryMarshal.GetReference(record)) == 0
                ? new FileStamp(MemoryMarshal.Read<long>(record[40..]), Time(record[112..]), Time(record[96..]), MemoryMarshal.Read<ulong>(record[32..]), null)
                : FileStamp.Missing;
        }

        /// <summary>秒と nano 秒の対からの日時</summary>
        private static DateTime Time(ReadOnlySpan<byte> stamp) =>
            DateTime.UnixEpoch.AddTicks((MemoryMarshal.Read<long>(stamp) * TimeSpan.TicksPerSecond) + (MemoryMarshal.Read<uint>(stamp[8..]) / TimeSpan.NanosecondsPerTick));

        [DllImport("libc", EntryPoint = "statx", BestFitMapping = false, ThrowOnUnmappableChar = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        private static extern int StatX(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, ref byte record);
    }
}
