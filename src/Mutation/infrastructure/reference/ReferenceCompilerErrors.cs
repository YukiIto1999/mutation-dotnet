using Microsoft.Build.Logging.StructuredLogger;
using CompilerTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Infrastructure.Reference;

/// <summary>build の非零終了を compiler の診断に帰属できるかの判定</summary>
internal static class ReferenceCompilerErrors
{
    /// <summary>binlog に記録された C# の診断の有無</summary>
    /// <param name="binlog">失敗した build の binlog の path</param>
    /// <returns>Csc が error を報告したことを確認できれば真</returns>
    public static bool RecordedIn(string binlog)
    {
        if (!File.Exists(binlog))
        {
            return false;
        }

        try
        {
            var found = false;
            BinaryLog.ReadBuild(binlog).VisitAllChildren<Error>(error =>
                found |= error.GetNearestParent<CompilerTask>() is { Name: "Csc" }
                    && error.Code is { Length: > 2 } code
                    && code.StartsWith("CS", StringComparison.Ordinal)
            );
            return found;
        }
        catch (Exception error) when (error is IOException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }
}
