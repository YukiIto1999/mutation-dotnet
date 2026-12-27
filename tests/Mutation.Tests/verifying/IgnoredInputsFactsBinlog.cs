using System.IO.Compression;
using Microsoft.Build.Framework;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;

namespace Mutation.Tests;

/// <summary>評価の event の列を記録した binlog と、その終端や中身を壊した写し</summary>
public sealed partial class IgnoredInputsFacts
{
    /// <summary>一時 directory に記録した binlog の読み取り</summary>
    /// <typeparam name="T">読み取りの結果の型</typeparam>
    /// <param name="events">binlog に記録する event の列</param>
    /// <param name="read">記録した binlog の path を受ける読み取り</param>
    /// <returns>読み取りの結果</returns>
    private static T Read<T>(BuildEventArgs[] events, Func<string, T> read)
    {
        var directory = Directory.CreateTempSubdirectory("ignored-inputs-facts").FullName;
        try
        {
            var binlog = Path.Combine(directory, "build.binlog");
            var source = new EventArgsDispatcher();
            var logger = new BinaryLogger
            {
                Parameters = $"{binlog};ProjectImports=None;OmitInitialInfo",
            };
            logger.Initialize(source);
            foreach (var recorded in events)
            {
                source.Dispatch(recorded);
            }

            logger.Shutdown();
            return read(binlog);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>終端側を失った binlog の写し</summary>
    /// <param name="binlog">完全な binlog</param>
    /// <param name="dropped">展開した記録の末尾から除く byte 数</param>
    /// <returns>同じ directory に置いた切れた binlog の path</returns>
    private static string Truncated(string binlog, int dropped) =>
        Rewritten(binlog, records => records[..^dropped]);

    /// <summary>最初の評価の終わりの記録の、長さを保って中身だけを壊した binlog の写し</summary>
    /// <param name="binlog">完全な binlog</param>
    /// <returns>同じ directory に置いた壊れた binlog の path</returns>
    private static string Damaged(string binlog) =>
        Rewritten(
            binlog,
            records =>
            {
                // 記録の列は、形式の版と読める最も古い版の後に、種類、長さ、中身の順で並ぶ
                const int evaluationFinished = 15;
                using var reader = new BinaryReader(new MemoryStream(records));
                reader.BaseStream.Position = 2 * sizeof(int);
                while (true)
                {
                    var kind = reader.Read7BitEncodedInt();
                    var length = reader.Read7BitEncodedInt();
                    if (kind == evaluationFinished)
                    {
                        records.AsSpan((int)reader.BaseStream.Position, length).Fill(byte.MaxValue);
                        return records;
                    }

                    reader.BaseStream.Position += length;
                }
            }
        );

    /// <summary>展開した記録の列を書き換えた binlog の写し</summary>
    /// <param name="binlog">完全な binlog</param>
    /// <param name="rewrite">展開した記録の列の書き換え</param>
    /// <returns>同じ directory に置いた写しの path</returns>
    private static string Rewritten(string binlog, Func<byte[], byte[]> rewrite)
    {
        using var expanded = new MemoryStream();
        using (var source = new GZipStream(File.OpenRead(binlog), CompressionMode.Decompress))
        {
            source.CopyTo(expanded);
        }

        var rewritten = Path.Combine(Path.GetDirectoryName(binlog)!, "rewritten.binlog");
        using var target = new GZipStream(File.Create(rewritten), CompressionLevel.Optimal);
        target.Write(rewrite(expanded.ToArray()));
        return rewritten;
    }

    /// <summary>開始と終了が揃った一件の評価</summary>
    /// <param name="evaluation">評価の識別子</param>
    /// <param name="project">評価した project の絶対 path</param>
    /// <param name="properties">評価の終わりに記録する property</param>
    /// <returns>開始と終了の event の組</returns>
    private static BuildEventArgs[] Evaluated(
        int evaluation,
        string project,
        params (string Name, string Value)[] properties
    ) => [Started(evaluation, project), Finished(evaluation, project, properties)];

    /// <summary>評価の開始の event</summary>
    /// <param name="evaluation">評価の識別子</param>
    /// <param name="project">評価する project の絶対 path</param>
    /// <returns>MSBuild が評価の初めに記録する event</returns>
    private static ProjectEvaluationStartedEventArgs Started(int evaluation, string project) =>
        new("Evaluation started")
        {
            ProjectFile = project,
            BuildEventContext = Context(evaluation),
        };

    /// <summary>property を持つ評価の終了の event</summary>
    /// <param name="evaluation">評価の識別子</param>
    /// <param name="project">評価した project の絶対 path</param>
    /// <param name="properties">記録する property の名前と値の列</param>
    /// <returns>MSBuild が評価の終わりに記録する event</returns>
    private static ProjectEvaluationFinishedEventArgs Finished(
        int evaluation,
        string project,
        params (string Name, string Value)[] properties
    ) =>
        new("Evaluation finished")
        {
            ProjectFile = project,
            BuildEventContext = Context(evaluation),
            Properties = properties
                .Select(property => new KeyValuePair<string, string>(property.Name, property.Value))
                .ToArray(),
        };

    /// <summary>評価だけを識別する build の文脈</summary>
    /// <param name="evaluation">評価の識別子</param>
    /// <returns>評価以外の識別子を無効にした文脈</returns>
    private static BuildEventContext Context(int evaluation) =>
        new(
            BuildEventContext.InvalidSubmissionId,
            1,
            evaluation,
            BuildEventContext.InvalidProjectInstanceId,
            BuildEventContext.InvalidProjectContextId,
            BuildEventContext.InvalidTargetId,
            BuildEventContext.InvalidTaskId
        );
}
