using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>対象の build の実行と binlog の取得</summary>
/// <remarks>
/// 増分 build は、入力の更新時刻が成果物より古い compile を省く。省いた compile の csc の引数は binlog に残らず、時刻に現れない変更と generator や analyzer が直接読む入力の変更も見落とす。
/// そこで、全 project の CoreCompile だけを必ず走らせる。SDK の CoreCompile は $(NonExistentFile) を出力に数えるので、存在しない path を与えると常に古いと判定される。
/// restore、参照の解決、複写は増分のまま残る。Clean と `--no-incremental` は、それらも含めて全 target をやり直すので使わない
/// </remarks>
internal static class BuildExecution
{
    /// <summary>CoreCompile を常に古いと判定させる global property</summary>
    private const string CompileAlways = "-p:NonExistentFile=__NonExistentSubDir__/__NonExistentFile__";

    /// <summary>framework の指定を反映した全テスト project の build</summary>
    /// <param name="projects">対象とテストの project の特定の列</param>
    /// <param name="workDirectory">build の入口と binlog を置く作業 directory</param>
    /// <param name="cancellation">build を中断する要求</param>
    /// <returns>成功なら binlog の path、失敗なら build 出力付きの失敗</returns>
    public static async Task<Result<string, PipelineFailure>> RunAsync(
        IReadOnlyList<TargetProjects> projects,
        string workDirectory,
        CancellationToken cancellation
    )
    {
        if (cancellation.IsCancellationRequested)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        }

        Directory.CreateDirectory(workDirectory);
        var entry = projects.All(project => project.TargetFramework is null)
            ? BuildEntry([.. projects.Select(project => project.TestProjectPath).Distinct(StringComparer.Ordinal)], workDirectory)
            : await BuildEntries.WriteAsync(projects, workDirectory).ConfigureAwait(false);
        var binlogPath = Path.Combine(workDirectory, "build.binlog");
        using var process = new Process { StartInfo = StartInfo(entry, projects[0].Configuration, binlogPath, cancellation.CanBeCanceled) };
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

    /// <summary>binlog を書く `dotnet build` の起動</summary>
    /// <param name="entry">build する project か solution の path</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="binlogPath">binlog の path</param>
    /// <param name="cancellable">取り消しで殺し得る build か</param>
    /// <returns>出力を読み取る起動の指定</returns>
    private static ProcessStartInfo StartInfo(string entry, string configuration, string binlogPath, bool cancellable)
    {
        var startInfo = new ProcessStartInfo(
            DotnetHost.Resolve(),
            ["build", entry, "-c", configuration, $"-bl:{binlogPath}", "--nologo", "-v:q", CompileAlways]
        )
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (cancellable)
        {
            startInfo.ArgumentList.Add("--disable-build-servers");
            // build server を使わないので、診断を止めた環境が常駐の process に残らない
            RuntimeFiles.Suppress(startInfo);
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
