using System.Diagnostics;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>テスト基盤の通常の起動による、新規 process でのテストの実行</summary>
/// <remarks>
/// Microsoft.Testing.Platform のテスト実行体は `dotnet exec` で直接起動し、TRX 拡張に結果を書かせる。
/// VSTest のテスト project は `dotnet test --no-build` で実行し、TRX logger に結果を書かせる。
/// 判定の根拠は終了コードと TRX の記録だけで、端末出力の文字列を読まない
/// </remarks>
public sealed class NativeTestRuns : INativeTestRuns
{
    /// <summary>結果 file の名前</summary>
    private const string ReportName = "results.trx";

    /// <inheritdoc />
    public async Task<NativeTestRun> RunAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids,
        string resultsDirectory,
        string? publishedDirectory,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(resultsDirectory);
        var report = Path.Combine(resultsDirectory, ReportName);
        File.Delete(report);
        var arguments = Arguments(launch, uids, resultsDirectory);
        var command = ChildProcesses.Command(arguments);
        if (uids.Count > 0 && !launch.SelectsByUid)
        {
            return new NativeTestRun(
                new NativeTestCompletion.Abnormal($"{launch.Runner} はテスト識別子による選択を受け付けない"),
                [],
                null,
                command,
                null,
                "",
                0
            );
        }

        var workingDirectory = launch.Runner == NativeRunner.TestingPlatformApplication
            ? Path.GetDirectoryName(launch.TargetPath) ?? "."
            : Path.GetDirectoryName(launch.TestProject) ?? ".";
        using var pipes = MtpPipeDirectory.CreateIfNeeded(launch.Runner);
        var exit = await ChildProcesses
            .RunDotnetAsync(arguments, workingDirectory, timeout, cancellation, pipes?.EnvironmentEntry)
            .ConfigureAwait(false);
        var trx = exit.ExitCode is null ? null : TrxResults.Read(report);
        if (publishedDirectory is not null && trx is not null)
        {
            var publishedReport = Path.Combine(publishedDirectory, ReportName);
            if (trx.HasAttachments)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(publishedDirectory)!);
                Directory.Move(resultsDirectory, publishedDirectory);
            }
            else
            {
                Directory.CreateDirectory(publishedDirectory);
                File.Move(report, publishedReport);
            }
            report = publishedReport;
        }
        return new NativeTestRun(
            Completion(exit, trx, launch.Runner, timeout),
            trx?.Results ?? [],
            exit.ExitCode,
            command,
            trx is null ? null : report,
            exit.OutputTail,
            exit.ElapsedMs
        );
    }

    /// <inheritdoc />
    public Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(NativeTestLaunch launch, IReadOnlyList<string> uids) =>
        launch.SelectsByUid
            ? MtpTestIds.Map(launch.TargetPath, uids)
            : Result.Failed(new ReferenceFailure("select", $"{launch.Runner} はテスト識別子による選択を受け付けない"));

    /// <inheritdoc />
    public Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(NativeTestLaunch launch, IReadOnlyList<string> uids) =>
        launch.SelectsByUid ? ExpectedTestIds(launch, uids) : XunitVstestTestIds.Map(launch.TargetPath, uids);

    /// <summary>起動の形ごとの dotnet の引数</summary>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="uids">実行するテストの識別子。空なら全件</param>
    /// <param name="resultsDirectory">結果 file を書く directory</param>
    /// <returns>dotnet へ渡す引数</returns>
    public static IReadOnlyList<string> Arguments(NativeTestLaunch launch, IReadOnlyList<string> uids, string resultsDirectory) =>
        launch.Runner switch
        {
            NativeRunner.TestingPlatformApplication =>
            [
                "exec",
                launch.TargetPath,
                "--results-directory",
                resultsDirectory,
                "--report-trx",
                "--report-trx-filename",
                ReportName,
                .. uids.Count > 0 ? ["--filter-uid", .. uids] : Array.Empty<string>(),
            ],
            NativeRunner.Vstest =>
            [
                "test",
                launch.TestProject,
                "--no-build",
                "-c",
                launch.Configuration,
                .. launch.TargetFramework is { } tfm ? new[] { "-f", tfm } : Array.Empty<string>(),
                "--nologo",
                "--results-directory",
                resultsDirectory,
                "--logger",
                $"trx;LogFileName={ReportName}",
            ],
            _ => throw new UnreachableException($"未知の起動の形 {launch.Runner}"),
        };

    /// <summary>終了コードと TRX の記録からの終わり方の分類</summary>
    /// <param name="exit">子 process の終わり方</param>
    /// <param name="trx">読めた TRX。無ければ不在</param>
    /// <param name="runner">起動の形</param>
    /// <param name="timeout">期限</param>
    /// <returns>終わり方</returns>
    internal static NativeTestCompletion Completion(ChildExit exit, TrxReport? trx, NativeRunner runner, TimeSpan timeout) =>
        exit switch
        {
            { Cancelled: true } => new NativeTestCompletion.Cancelled(),
            { TimedOut: true } => new NativeTestCompletion.TimedOut(timeout.TotalSeconds),
            { StartFailure: { } reason } => new NativeTestCompletion.Abnormal($"起動できない: {reason}"),
            _ when trx is null => new NativeTestCompletion.Abnormal($"終了コード {exit.ExitCode} で、TRX の結果が無いか読めない"),
            _ when trx.SummaryOutcome is not ("Completed" or "Passed" or "Failed") =>
                new NativeTestCompletion.Abnormal($"TRX の走行の結末が {trx.SummaryOutcome ?? "(なし)"}"),
            { ExitCode: 0 } when trx.SummaryOutcome != "Failed" => new NativeTestCompletion.Passed(),
            { ExitCode: { } code } when code == FailureExitCode(runner)
                && trx.Results.Any(result => result.Outcome == NativeTestOutcome.Failed) =>
                new NativeTestCompletion.TestsFailed(code),
            _ => new NativeTestCompletion.Abnormal($"テストの失敗を示さない終了コード {exit.ExitCode}"),
        };

    /// <summary>テストの失敗だけを示す終了コード。Microsoft.Testing.Platform は 2、VSTest は 1</summary>
    private static int FailureExitCode(NativeRunner runner) =>
        runner == NativeRunner.TestingPlatformApplication ? 2 : 1;
}
