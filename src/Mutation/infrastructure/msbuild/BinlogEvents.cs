using Microsoft.Build.Framework;
using Microsoft.Build.Logging.StructuredLogger;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog の event を記録順に読み取る処理</summary>
/// <remarks>
/// binlog を書いた SDK がこの読み手より新しければ未知の種類の記録と既知の記録に足された項目が出現
/// 必要な記録の既知の項目は読めているのでどちらも失敗にしない扱い
/// </remarks>
internal static class BinlogEvents
{
    /// <summary>必要な種類の記録だけを展開した読み取り</summary>
    /// <param name="path">読み取る binlog の path</param>
    /// <param name="needed">展開する記録の種類の判定</param>
    /// <param name="observe">展開した event の受け手</param>
    /// <returns>最後まで読めなかった理由(読めれば不在)</returns>
    public static string? Replay(
        string path,
        BinaryLogEventFilter needed,
        Action<BuildEventArgs> observe
    )
    {
        string? unreadable = null;
        var reader = new BinLogReader { EventFilter = needed };
        reader.OnException += error => unreadable ??= error.Message;
        reader.RecoverableReadError += error =>
        {
            if (error.ErrorType == ReaderErrorType.UnknownFormatOfEventData)
            {
                unreadable ??= error.GetFormattedMessage();
            }
        };
        reader.AnyEventRaised += (_, args) => observe(args);
        reader.Replay(path);

        // BinLogReader は終端の無い binlog でも読めない記録でも例外を投げずに読み取りを終了
        return unreadable
            ?? (reader.HasEncounteredTruncation ? "binlog が終端の記録の前で切れている" : null);
    }
}
