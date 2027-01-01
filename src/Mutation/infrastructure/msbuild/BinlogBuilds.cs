using System.Xml.Linq;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>`dotnet build` の実行と binlog の取得</summary>
/// <remarks>
/// 増分 build で省くのは入力の更新時刻が成果物より古い compile
/// 省いた compile の csc の引数は binlog に記録なし
/// 時刻に現れない変更と generator や analyzer が直接読む入力の変更も見落とし
/// そこで全 project の CoreCompile だけを必ず実行
/// SDK の CoreCompile は $(NonExistentFile) を出力に数えるので存在しない path を与えると常に古いとの判定
/// restore と参照の解決と複写は増分のまま
/// Clean と `--no-incremental` はそれらも含めて全 target をやり直すので不使用
/// </remarks>
public sealed class BinlogBuilds : IBinlogBuilds
{
    /// <summary>CoreCompile を常に古いと判定させる global property</summary>
    private const string CompileAlways =
        "-p:NonExistentFile=__NonExistentSubDir__/__NonExistentFile__";

    /// <inheritdoc />
    public async Task<Result<string, PipelineFailure>> BuildAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(workDirectory);
        var entry = projects.All(project => project.TargetFramework is null)
            ? BuildEntry(
                [
                    .. projects
                        .Select(project => project.TestProjectPath)
                        .Distinct(StringComparer.Ordinal),
                ],
                workDirectory
            )
            : await BuildEntries.WriteAsync(projects, workDirectory).ConfigureAwait(false);
        var binlogPath = Path.Combine(workDirectory, "build.binlog");
        string[] arguments =
        [
            "build",
            entry,
            "-c",
            projects[0].Configuration,
            $"-bl:{binlogPath}",
            "--nologo",
            "-v:q",
            CompileAlways,
            "--disable-build-servers",
        ];
        // SDK を選ぶ global.json を探す起点は作業 directory
        // 利用者がどこから走行を始めても project が指す SDK での build
        var directory = Path.GetDirectoryName(projects[0].TestProjectPath)!;
        var exit = await ChildProcesses
            .RunDotnetAsync(arguments, directory, RunLimits.None, cancellation)
            .ConfigureAwait(false);
        return exit switch
        {
            { Cancelled: true } => Result.Failed<PipelineFailure>(
                new PipelineFailure.Interrupted()
            ),
            { ExitCode: 0 } => Result.Succeeded(binlogPath),
            _ => Result.Failed<PipelineFailure>(
                new PipelineFailure.BuildFailed(exit.StartFailure ?? exit.OutputTail)
            ),
        };
    }

    /// <summary>
    /// build へ渡す入口の決定
    /// 対象が複数なら全テスト project を並べた solution の書き出し
    /// </summary>
    /// <param name="testProjectPaths">build するテスト project の絶対 path の列</param>
    /// <param name="workDirectory">solution を書き出す作業 directory</param>
    /// <returns>
    /// 単一なら project の path
    /// 複数なら生成した solution の path
    /// </returns>
    private static string BuildEntry(IReadOnlyList<string> testProjectPaths, string workDirectory)
    {
        if (testProjectPaths.Count == 1)
        {
            return testProjectPaths[0];
        }

        var solutionPath = Path.Combine(workDirectory, "build-targets.slnx");
        var solution = new XElement(
            "Solution",
            testProjectPaths.Select(path => new XElement("Project", new XAttribute("Path", path)))
        );
        File.WriteAllText(solutionPath, solution.ToString());
        return solutionPath;
    }
}
