using System.IO.Compression;
using Microsoft.Build.Framework;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using BinaryLogger = Microsoft.Build.Logging.StructuredLogger.BinaryLogger;
using EventArgsDispatcher = Microsoft.Build.Logging.StructuredLogger.EventArgsDispatcher;

namespace Mutation.Tests;

/// <summary>無視対象の省略の根拠にする生成先を binlog の評価から読む境界の検査</summary>
/// <remarks>StructuredLogger の BinaryLogger は記録の間だけ process の環境変数を書き換えるため他の検査と並行させない</remarks>
[NotInParallel]
public sealed partial class IgnoredInputsFacts
{
    /// <summary>隔離した build の作業領域の基点</summary>
    private static readonly string Workspace = Path.Combine(
        Path.GetTempPath(),
        "ignored-inputs-facts",
        "workspace"
    );

    /// <summary>作業領域の中で生成先を評価した project</summary>
    private static readonly string Target = Path.Combine(Workspace, "Target", "Target.csproj");

    /// <summary>作業領域の project の各評価が記録した領域内の生成先の集合</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Outputs_come_from_every_workspace_evaluation_inside_the_workspace()
    {
        var external = Path.Combine(
            Path.GetDirectoryName(Workspace)!,
            "outside",
            "External",
            "External.csproj"
        );
        var escaping = Path.Combine(Workspace, "Escaping", "Escaping.csproj");
        var outputs = Read(
            [
                .. Evaluated(
                    1,
                    Target,
                    ("BaseOutputPath", @"bin\"),
                    ("BaseIntermediateOutputPath", @"obj\"),
                    ("OutputPath", @"bin\Release\net8.0\"),
                    ("intermediateoutputpath", "obj/Release/net8.0/"),
                    (
                        "MSBuildProjectExtensionsPath",
                        Path.Combine(Workspace, "Target", "obj") + Path.DirectorySeparatorChar
                    ),
                    ("TargetPath", "bin/Release/net8.0/Target.dll")
                ),
                .. Evaluated(
                    2,
                    Target,
                    ("OutputPath", @"bin\Release\net10.0\"),
                    ("IntermediateOutputPath", @"obj\Release\net10.0\")
                ),
                .. Evaluated(3, external, ("OutputPath", "../../workspace/Target/leak/")),
                .. Evaluated(
                    4,
                    escaping,
                    ("OutputPath", "../../escaped/"),
                    ("BaseOutputPath", "  "),
                    ("ArtifactsPath", "./")
                ),
                Started(5, Path.Combine(Workspace, "Unfinished", "Unfinished.csproj")),
                Finished(
                    6,
                    Path.Combine(Workspace, "Unstarted", "Unstarted.csproj"),
                    ("OutputPath", "bin/")
                ),
            ],
            binlog => IgnoredInputs.EvaluatedOutputs(Workspace, binlog)
        );

        string[] expected =
        [
            Path.Combine(Workspace, "Target", "bin"),
            Path.Combine(Workspace, "Target", "obj"),
            Path.Combine(Workspace, "Target", "bin", "Release", "net8.0"),
            Path.Combine(Workspace, "Target", "obj", "Release", "net8.0"),
            Path.Combine(Workspace, "Target", "bin", "Release", "net10.0"),
            Path.Combine(Workspace, "Target", "obj", "Release", "net10.0"),
        ];
        await Assert.That(outputs.ToArray()).IsEquivalentTo(expected);
    }

    /// <summary>終端の記録の前で切れた binlog の拒否</summary>
    /// <param name="dropped">展開した記録の末尾から除く byte 数</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(1)]
    [Arguments(16)]
    public async Task A_binlog_cut_before_its_end_record_is_refused(int dropped)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                Evaluated(1, Target, ("OutputPath", "bin/")),
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, Truncated(binlog, dropped))
            )
        );

        await Assert.That(error.Message).IsNotEmpty();
    }

    /// <summary>評価の終わりの記録の中身を読めない binlog は、終端まで揃っていても、その評価を飛ばさずに拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_binlog_with_an_unreadable_evaluation_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "fixture/")),
                    .. Evaluated(2, Target, ("OutputPath", "bin/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, Damaged(binlog))
            )
        );

        await Assert.That(error.Message).IsNotEmpty();
    }

    /// <summary>一つの評価に同じ生成先の property が二つある binlog は、後に正しい評価が続いても拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_duplicated_output_property_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "bin/"), ("OUTPUTPATH", "fixture/")),
                    .. Evaluated(2, Target, ("OutputPath", "bin/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, binlog)
            )
        );

        await Assert.That(error.Message).Contains("OUTPUTPATH");
    }

    /// <summary>同じ評価の終了が二度ある binlog の拒否</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_repeated_evaluation_end_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "bin/")),
                    Finished(1, Target, ("OutputPath", "fixture/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, binlog)
            )
        );

        await Assert.That(error.Message).Contains("評価 1 の終了");
    }

    /// <summary>終端の前で切れた binlog は、読めた範囲に重複があっても、読み切れないことを理由に拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_cut_binlog_is_refused_as_unreadable_before_any_ambiguity()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Read(
                [
                    .. Evaluated(1, Target, ("OutputPath", "bin/")),
                    Finished(1, Target, ("OutputPath", "fixture/")),
                ],
                binlog => IgnoredInputs.EvaluatedOutputs(Workspace, Truncated(binlog, 1))
            )
        );

        await Assert.That(error.Message).DoesNotContain("評価 1 の終了");
    }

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
