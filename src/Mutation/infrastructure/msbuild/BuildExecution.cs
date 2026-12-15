using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>対象の初回 build の実行と binlog の取得</summary>
public static class BuildExecution
{
    /// <summary>全テスト project の binlog 付き build と binlog path の取得</summary>
    /// <param name="testProjectPaths">build するテスト project の絶対 path の列</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="workDirectory">binlog を置く作業 directory</param>
    /// <param name="cancellation">build を中断する要求</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    public static Task<Result<string, PipelineFailure>> BuildWithBinlog(
        IReadOnlyList<string> testProjectPaths,
        string configuration,
        string workDirectory,
        CancellationToken cancellation = default
    ) => RunBuildAsync(testProjectPaths, configuration, workDirectory, forceRebuild: false, cancellation);

    /// <summary>増分 build を無効化し csc の再実行を強制する build と binlog path の取得</summary>
    /// <remarks>増分 build では up-to-date な project の CoreCompile ごと省かれ、csc 引数が binlog に残らないため</remarks>
    /// <param name="testProjectPaths">build するテスト project の絶対 path の列</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="workDirectory">binlog を置く作業 directory</param>
    /// <param name="cancellation">再 build を中断する要求</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    public static Task<Result<string, PipelineFailure>> RebuildWithBinlog(
        IReadOnlyList<string> testProjectPaths,
        string configuration,
        string workDirectory,
        CancellationToken cancellation = default
    ) => RunBuildAsync(testProjectPaths, configuration, workDirectory, forceRebuild: true, cancellation);

    /// <summary>framework の指定を反映した test project の build</summary>
    internal static async Task<Result<string, PipelineFailure>> BuildSelectedAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        bool forceRebuild,
        CancellationToken cancellation,
        IReadOnlyList<ProjectRefresh>? refresh = null
    )
    {
        var configuration = projects[0].Configuration;
        Directory.CreateDirectory(workDirectory);
        if (refresh is not null)
        {
            var cleanEntry = await BuildEntries.WriteCleanAsync(refresh, workDirectory).ConfigureAwait(false);
            var clean = await RunEntryAsync(cleanEntry, configuration, workDirectory, forceRebuild: false, cancellation, logName: "refresh-clean.binlog", cleanOnly: true).ConfigureAwait(false);
            if (clean.IsFailed(out var failed, out _))
            {
                return failed;
            }
        }
        var logName = refresh is null ? null : "refresh.binlog";
        if (projects.All(p => p.TargetFramework is null))
        {
            var paths = projects.Select(p => p.TestProjectPath).Distinct(StringComparer.Ordinal).ToArray();
            return await RunEntryAsync(BuildEntry(paths, workDirectory), configuration, workDirectory, forceRebuild, cancellation, logName).ConfigureAwait(false);
        }

        var entry = await BuildEntries.WriteAsync(projects, workDirectory).ConfigureAwait(false);
        return await RunEntryAsync(entry, configuration, workDirectory, forceRebuild, cancellation, logName).ConfigureAwait(false);
    }

    /// <summary>framework を絞らない project または solution の build</summary>
    private static Task<Result<string, PipelineFailure>> RunBuildAsync(
        IReadOnlyList<string> testProjectPaths,
        string configuration,
        string workDirectory,
        bool forceRebuild,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(workDirectory);
        return RunEntryAsync(BuildEntry(testProjectPaths, workDirectory), configuration, workDirectory, forceRebuild, cancellation);
    }

    /// <summary>dotnet build の実行と結果の取り込み</summary>
    private static async Task<Result<string, PipelineFailure>> RunEntryAsync(
        string entry,
        string configuration,
        string workDirectory,
        bool forceRebuild,
        CancellationToken cancellation,
        string? logName = null,
        bool cleanOnly = false
    )
    {
        if (cancellation.IsCancellationRequested)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        }

        var binlogName = logName ?? (forceRebuild ? "rebuild.binlog" : "build.binlog");
        var binlogPath = Path.Combine(workDirectory, binlogName);
        var startInfo = StartInfo(entry, configuration, binlogPath, cleanOnly, forceRebuild, cancellation.CanBeCanceled);
        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var output = new StringBuilder();
        var stdout = Drain(process.StandardOutput, output);
        var stderr = Drain(process.StandardError, output);
        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The build exited between cancellation and Kill; its redirected pipes still need draining.
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        }
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var text = output.ToString();
            var tail = text.Length <= 4000 ? text : text[^4000..];
            return Result.Failed<PipelineFailure>(new PipelineFailure.BuildFailed(tail));
        }

        return Result.Succeeded(binlogPath);
    }

    private static ProcessStartInfo StartInfo(string entry, string configuration, string binlogPath, bool cleanOnly, bool forceRebuild, bool cancellable)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = DotnetHost.Resolve(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(cleanOnly ? "msbuild" : "build");
        startInfo.ArgumentList.Add(entry);
        if (cleanOnly)
        {
            startInfo.ArgumentList.Add("-noAutoResponse");
        }
        else
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(configuration);
        }
        startInfo.ArgumentList.Add($"-bl:{binlogPath}");
        startInfo.ArgumentList.Add(cleanOnly ? "-nologo" : "--nologo");
        startInfo.ArgumentList.Add("-v:q");
        if (cleanOnly || cancellable)
        {
            startInfo.ArgumentList.Add(cleanOnly ? "-nr:false" : "--disable-build-servers");
            // 取り消しで殺し得る build。build server を使わないので、診断を止めた環境が常駐の process に残らない
            RuntimeFiles.Suppress(startInfo);
        }
        if (forceRebuild)
        {
            startInfo.ArgumentList.Add("--no-incremental");
        }
        return startInfo;
    }

    /// <summary>build へ渡す入口の決定。対象が複数なら全テスト project を並べた solution を書き出す</summary>
    /// <param name="testProjectPaths">build するテスト project の絶対 path の列</param>
    /// <param name="workDirectory">solution を書き出す作業 directory</param>
    /// <returns>単一なら project の path、複数なら生成した solution の path</returns>
    private static string BuildEntry(IReadOnlyList<string> testProjectPaths, string workDirectory)
    {
        if (testProjectPaths.Count == 1)
        {
            return testProjectPaths[0];
        }

        var solutionPath = Path.Combine(workDirectory, "build-targets.slnx");
        var solution = new XElement(
            "Solution",
            testProjectPaths
                .Distinct(StringComparer.Ordinal)
                .Select(path => new XElement("Project", new XAttribute("Path", path)))
        );
        File.WriteAllText(solutionPath, solution.ToString());
        return solutionPath;
    }

    /// <summary>子 process の出力の吸い上げ</summary>
    private static async Task Drain(TextReader reader, StringBuilder sink)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            lock (sink)
            {
                sink.AppendLine(line);
                if (sink.Length > 8000)
                {
                    sink.Remove(0, sink.Length - 4000);
                }
            }
        }
    }
}
