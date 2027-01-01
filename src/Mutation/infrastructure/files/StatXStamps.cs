using System.Runtime.InteropServices;
using Mutation.Domain;

namespace Mutation.Infrastructure;

/// <summary>Linux の statx での file の状態の取得</summary>
internal static class StatXStamps
{
    /// <summary>path を現在の directory から解決する指定</summary>
    private const int CurrentDirectory = -100;

    /// <summary>link の指す先を調べる指定</summary>
    private const int Follow = 0;

    /// <summary>link 自身を調べる指定</summary>
    private const int NoFollow = 0x100;

    /// <summary>長さ・日時・inode を含む基本の項目を求める指定</summary>
    private const uint BasicFields = 0x7ff;

    /// <summary>kernel が書く構造体の大きさ</summary>
    private const int RecordSize = 256;

    /// <summary>mode のうち file の種類を表す bit</summary>
    private const int KindBits = 0xF000;

    /// <summary>statx を呼べるか</summary>
    public static bool Available { get; } =
        OperatingSystem.IsLinux()
        && NativeLibrary.TryLoad("libc", out var libc)
        && NativeLibrary.TryGetExport(libc, "statx", out _);

    /// <inheritdoc cref="FileStamps.Of" />
    public static FileStamp Of(string path) => Read(path, Follow);

    /// <inheritdoc cref="FileStamps.OfEntry" />
    public static FileStamp OfEntry(FileSystemInfo entry) =>
        Read(entry.FullName, NoFollow) with
        {
            LinkTarget = entry.LinkTarget,
        };

    /// <inheritdoc cref="FileStamps.SpecialKind" />
    public static string? SpecialKind(string path)
    {
        Span<byte> record = stackalloc byte[RecordSize];
        return TryRead(path, Follow, record)
            ? (MemoryMarshal.Read<ushort>(record[28..]) & KindBits) switch
            {
                0x1000 => "fifo",
                0xC000 => "socket",
                0x2000 or 0x6000 => "device",
                _ => null,
            }
            : null;
    }

    /// <summary>file の状態の取得</summary>
    /// <param name="path">file の絶対 path</param>
    /// <param name="link">link の扱いの指定</param>
    /// <returns>link の指す先を持たない状態(読めなければ Missing)</returns>
    private static FileStamp Read(string path, int link)
    {
        Span<byte> record = stackalloc byte[RecordSize];
        return TryRead(path, link, record)
            ? new FileStamp(
                MemoryMarshal.Read<long>(record[40..]),
                Time(record[112..]),
                Time(record[96..]),
                MemoryMarshal.Read<ulong>(record[32..]),
                null
            )
            : FileStamp.Missing;
    }

    /// <summary>kernel が書く構造体の取得</summary>
    /// <param name="path">file の絶対 path</param>
    /// <param name="link">link の扱いの指定</param>
    /// <param name="record">書き込む RecordSize の領域</param>
    /// <returns>読めたか</returns>
    private static bool TryRead(string path, int link, Span<byte> record) =>
        StatX(CurrentDirectory, path, link, BasicFields, ref MemoryMarshal.GetReference(record))
        == 0;

    /// <summary>秒と nano 秒の対からの日時</summary>
    private static DateTime Time(ReadOnlySpan<byte> stamp) =>
        DateTime.UnixEpoch.AddTicks(
            (MemoryMarshal.Read<long>(stamp) * TimeSpan.TicksPerSecond)
                + (MemoryMarshal.Read<uint>(stamp[8..]) / TimeSpan.NanosecondsPerTick)
        );

    [DllImport("libc", EntryPoint = "statx", BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int StatX(
        int directory,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags,
        uint mask,
        ref byte record
    );
}
