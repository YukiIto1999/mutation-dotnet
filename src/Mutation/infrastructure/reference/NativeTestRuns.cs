using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Processes;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>テスト基盤の通常の起動による、新規 process でのテストの実行</summary>
/// <remarks>
/// Microsoft.Testing.Platform のテスト実行体は server mode の子 process で起動し、実行体が送るテストごとの状態を受ける (<see cref="PlatformTestRuns"/>)。
/// VSTest のテスト project は `dotnet test --no-build` で実行し、TRX logger に結果を書かせる。
/// 判定の根拠は終了コードとテスト基盤の記録だけで、端末出力の文字列を読まない
/// </remarks>
public sealed class NativeTestRuns : INativeTestRuns
{
    /// <summary>結果 file の名前</summary>
    private const string ReportName = "results.trx";

    /// <inheritdoc />
    public Task<NativeTestRun> RunAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids,
        string resultsDirectory,
        string? publishedDirectory,
        RunLimits limits,
        CancellationToken cancellation
    ) =>
        launch.Runner switch
        {
            NativeRunner.TestingPlatformApplication => PlatformTestRuns.RunAsync(
                launch,
                uids,
                resultsDirectory,
                limits,
                cancellation
            ),
            _ when uids.Count > 0 => Task.FromResult(
                new NativeTestRun(
                    new NativeTestCompletion.Abnormal(
                        $"{launch.Runner} はテスト識別子による選択を受け付けない"
                    ),
                    [],
                    null,
                    ChildProcesses.Command(Arguments(launch, resultsDirectory)),
                    null,
                    "",
                    0
                )
            ),
            _ => RunVstestAsync(launch, resultsDirectory, publishedDirectory, limits, cancellation),
        };

    /// <inheritdoc />
    public Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    ) =>
        launch.SelectsByUid
            ? UidPositions(uids)
            : Result.Failed(
                new ReferenceFailure(
                    "select",
                    $"{launch.Runner} はテスト識別子による選択を受け付けない"
                )
            );

    /// <inheritdoc />
    public Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    ) => launch.SelectsByUid ? UidPositions(uids) : XunitVstestTestIds.Map(launch.TargetPath, uids);

    /// <summary>VSTest の `dotnet test` の引数</summary>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="resultsDirectory">結果 file を書く directory</param>
    /// <returns>dotnet へ渡す引数</returns>
    public static IReadOnlyList<string> Arguments(
        NativeTestLaunch launch,
        string resultsDirectory
    ) =>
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
        ];

    /// <summary>終了コードと TRX の記録からの VSTest の終わり方の分類</summary>
    /// <param name="exit">子 process の終わり方</param>
    /// <param name="trx">読めた TRX。無ければ不在</param>
    /// <param name="timeout">期限</param>
    /// <returns>終わり方</returns>
    internal static NativeTestCompletion Completion(
        ChildExit exit,
        TrxReport? trx,
        TimeSpan timeout
    ) =>
        exit switch
        {
            { Cancelled: true } => new NativeTestCompletion.Cancelled(),
            { Overrun: Overrun.Deadline } => new NativeTestCompletion.TimedOut(
                timeout.TotalSeconds
            ),
            { Overrun: Overrun.Memory exceeded } => new NativeTestCompletion.MemoryExceeded(
                exceeded.LimitBytes
            ),
            { StartFailure: { } reason } => new NativeTestCompletion.Abnormal(
                $"起動できない: {reason}"
            ),
            _ when trx is null => new NativeTestCompletion.Abnormal(
                $"終了コード {exit.ExitCode} で、TRX の結果が無いか読めない"
            ),
            _ when trx.SummaryOutcome is not ("Completed" or "Passed" or "Failed") =>
                new NativeTestCompletion.Abnormal(
                    $"TRX の走行の結末が {trx.SummaryOutcome ?? "(なし)"}"
                ),
            { ExitCode: 0 } when trx.SummaryOutcome != "Failed" =>
                new NativeTestCompletion.Passed(),
            { ExitCode: 1 }
                when trx.Results.Any(result => result.Outcome == NativeTestOutcome.Failed) =>
                new NativeTestCompletion.TestsFailed(1),
            _ => new NativeTestCompletion.Abnormal(
                $"テストの失敗を示さない終了コード {exit.ExitCode}"
            ),
        };

    /// <summary>MTP の結果が記録する UID から、入力の UID の位置への対応</summary>
    /// <remarks>server mode の結果は UID そのものを識別子に持つので、UID が相互に異なることだけを確かめる</remarks>
    /// <param name="uids">テスト基盤の識別子</param>
    /// <returns>UID から位置への一対一対応か、同じ UID が重なる失敗</returns>
    private static Result<Dictionary<string, int>, ReferenceFailure> UidPositions(
        IReadOnlyList<string> uids
    )
    {
        var positions = new Dictionary<string, int>(uids.Count, StringComparer.Ordinal);
        for (var position = 0; position < uids.Count; position++)
        {
            if (!positions.TryAdd(uids[position], position))
            {
                return Result.Failed(
                    new ReferenceFailure(
                        "uid-evidence",
                        $"テストの UID {uids[position]} が重なり、一対一に照合できない"
                    )
                );
            }
        }

        return Result.Succeeded(positions);
    }

    /// <summary>VSTest の `dotnet test` による一回の実行と TRX の公開</summary>
    private static async Task<NativeTestRun> RunVstestAsync(
        NativeTestLaunch launch,
        string resultsDirectory,
        string? publishedDirectory,
        RunLimits limits,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(resultsDirectory);
        var report = Path.Combine(resultsDirectory, ReportName);
        File.Delete(report);
        var arguments = Arguments(launch, resultsDirectory);
        var exit = await ChildProcesses
            .RunDotnetAsync(
                arguments,
                Path.GetDirectoryName(launch.TestProject)!,
                limits,
                cancellation
            )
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
            Completion(exit, trx, limits.Timeout),
            trx?.Results ?? [],
            exit.ExitCode,
            ChildProcesses.Command(arguments),
            trx is null ? null : report,
            exit.OutputTail,
            exit.ElapsedMs
        )
        {
            PeakBytes = exit.PeakBytes,
        };
    }
}
