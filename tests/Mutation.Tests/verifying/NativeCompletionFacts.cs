using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using Mutation.Infrastructure.Reference;
using Mutation.Platform;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>新規 process で走らせたテストの終わり方の、終了コードとテスト基盤の記録からの分類の検査</summary>
public sealed class NativeCompletionFacts
{
    /// <summary>期限</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    /// <summary>VSTest の走行は終了コードと TRX の要約と結果が揃って成功か失敗を示すときだけ成功か失敗とし、それ以外を異常とすること</summary>
    [Test]
    [Arguments(0, "Completed", "Passed,Skipped", nameof(NativeTestCompletion.Passed))]
    [Arguments(0, "Passed", "Passed", nameof(NativeTestCompletion.Passed))]
    [Arguments(0, "Failed", "Passed,Failed", nameof(NativeTestCompletion.Abnormal))]
    [Arguments(0, "Aborted", "Passed", nameof(NativeTestCompletion.Abnormal))]
    [Arguments(0, null, "Passed", nameof(NativeTestCompletion.Abnormal))]
    [Arguments(1, "Failed", "Passed,Failed", nameof(NativeTestCompletion.TestsFailed))]
    [Arguments(1, "Failed", "Passed,Skipped", nameof(NativeTestCompletion.Abnormal))]
    [Arguments(2, "Failed", "Failed", nameof(NativeTestCompletion.Abnormal))]
    public async Task Vstest_runs_pass_or_fail_only_when_exit_code_and_trx_agree(
        int exitCode,
        string? summary,
        string outcomes,
        string expected
    )
    {
        var results = outcomes
            .Split(',')
            .Select(
                (outcome, index) =>
                    new NativeTestResult(
                        $"t{index}",
                        $"T{index}",
                        Enum.Parse<NativeTestOutcome>(outcome),
                        outcome
                    )
            )
            .ToArray();

        var completion = NativeTestRuns.Completion(
            Exit(exitCode),
            new TrxReport(results, summary),
            Budget
        );

        await Assert.That(completion.GetType().Name).IsEqualTo(expected);
    }

    /// <summary>取り消し・期限切れ・常駐メモリの超過・起動の失敗・記録の欠落は、テストの記録がどうであれ成功にも失敗にもしないこと</summary>
    [Test]
    public async Task Interrupted_or_unrecorded_runs_are_neither_passes_nor_failures()
    {
        var passing = new TrxReport(
            [new NativeTestResult("t", "T", NativeTestOutcome.Passed, "Passed")],
            "Completed"
        );
        NativeTestResult[] passed = [.. passing.Results];

        await Assert
            .That(
                NativeTestRuns.Completion(
                    Exit(null) with
                    {
                        Cancelled = true,
                        Overrun = new Overrun.Deadline(),
                    },
                    passing,
                    Budget
                )
            )
            .IsTypeOf<NativeTestCompletion.Cancelled>();
        await Assert
            .That(
                NativeTestRuns.Completion(
                    Exit(null) with
                    {
                        Overrun = new Overrun.Deadline(),
                    },
                    passing,
                    Budget
                )
            )
            .IsEqualTo(new NativeTestCompletion.TimedOut(30));
        await Assert
            .That(
                NativeTestRuns.Completion(
                    Exit(null) with
                    {
                        Overrun = new Overrun.Memory(7),
                    },
                    passing,
                    Budget
                )
            )
            .IsEqualTo(new NativeTestCompletion.MemoryExceeded(7));
        await Assert
            .That(
                NativeTestRuns.Completion(
                    Exit(null) with
                    {
                        StartFailure = "no dotnet",
                    },
                    passing,
                    Budget
                )
            )
            .IsTypeOf<NativeTestCompletion.Abnormal>();
        await Assert
            .That(NativeTestRuns.Completion(Exit(0), null, Budget))
            .IsTypeOf<NativeTestCompletion.Abnormal>();
        await Assert
            .That(
                PlatformTestRuns.Completion(
                    Exit(null) with
                    {
                        Overrun = new Overrun.Deadline(),
                    },
                    true,
                    null,
                    passed,
                    Budget
                )
            )
            .IsTypeOf<NativeTestCompletion.Cancelled>();
        await Assert
            .That(
                PlatformTestRuns.Completion(
                    Exit(null) with
                    {
                        Overrun = new Overrun.Deadline(),
                    },
                    false,
                    null,
                    passed,
                    Budget
                )
            )
            .IsEqualTo(new NativeTestCompletion.TimedOut(30));
        await Assert
            .That(
                PlatformTestRuns.Completion(
                    Exit(null) with
                    {
                        Overrun = new Overrun.Memory(7),
                    },
                    true,
                    null,
                    passed,
                    Budget
                )
            )
            .IsTypeOf<NativeTestCompletion.Cancelled>();
        await Assert
            .That(
                PlatformTestRuns.Completion(
                    Exit(null) with
                    {
                        Overrun = new Overrun.Memory(7),
                    },
                    false,
                    null,
                    passed,
                    Budget
                )
            )
            .IsEqualTo(new NativeTestCompletion.MemoryExceeded(7));
        await Assert
            .That(
                PlatformTestRuns.Completion(
                    Exit(null) with
                    {
                        StartFailure = "no dotnet",
                    },
                    false,
                    null,
                    passed,
                    Budget
                )
            )
            .IsTypeOf<NativeTestCompletion.Abnormal>();
        await Assert
            .That(
                PlatformTestRuns.Completion(Exit(0), false, "server disconnected", passed, Budget)
            )
            .IsTypeOf<NativeTestCompletion.Abnormal>();
        await Assert
            .That(PlatformTestRuns.Completion(Exit(1), false, null, passed, Budget))
            .IsTypeOf<NativeTestCompletion.Abnormal>();
    }

    /// <summary>server mode の走行は進行中の状態を結果にせず、テスト単位の時間切れや取り消しを失敗より先に異常とし、例外は失敗とすること</summary>
    [Test]
    [Arguments("in-progress,passed,skipped", 2, nameof(NativeTestCompletion.Passed))]
    [Arguments("passed,failed", 2, nameof(NativeTestCompletion.TestsFailed))]
    [Arguments("in-progress,error", 1, nameof(NativeTestCompletion.TestsFailed))]
    [Arguments("failed,timed-out", 2, nameof(NativeTestCompletion.Abnormal))]
    [Arguments("passed,canceled", 2, nameof(NativeTestCompletion.Abnormal))]
    public async Task Platform_test_states_decide_the_completion_of_a_clean_exit(
        string states,
        int recorded,
        string expected
    )
    {
        var results = states
            .Split(',')
            .Select(
                (state, index) =>
                    PlatformTestRuns.Result(
                        new PlatformEvent($"uid-{index}", $"T{index}", state, "")
                    )
            )
            .OfType<NativeTestResult>()
            .ToArray();

        var completion = PlatformTestRuns.Completion(Exit(0), false, null, results, Budget);

        await Assert.That(results.Length).IsEqualTo(recorded);
        await Assert.That(completion.GetType().Name).IsEqualTo(expected);
    }

    /// <summary>UID で選ぶ実行体は UID を要求の位置へ一対一に対応させ、重なる UID と UID で選べない VSTest の選択を断ること</summary>
    [Test]
    public async Task Only_distinct_uids_of_a_platform_runner_are_expected()
    {
        var runs = new NativeTestRuns();
        var platform = new NativeTestLaunch(
            NativeRunner.TestingPlatformApplication,
            "/w/T.csproj",
            "/w/bin/T.dll",
            "Debug"
        );
        var vstest = platform with { Runner = NativeRunner.Vstest };

        var positions = runs.ExpectedTestIds(platform, ["b", "a"])
            .Match(
                ids => string.Join(',', ids.Select(pair => $"{pair.Key}={pair.Value}")),
                failure => failure.Stage
            );
        var duplicated = runs.ExpectedTestIds(platform, ["a", "b", "a"])
            .Match(_ => "", failure => failure.Stage);
        var unselectable = runs.ExpectedTestIds(vstest, ["a"])
            .Match(_ => "", failure => failure.Stage);

        await Assert.That(positions).IsEqualTo("b=0,a=1");
        await Assert.That(duplicated).IsEqualTo("uid-evidence");
        await Assert.That(unselectable).IsEqualTo("select");
    }

    /// <summary>VSTest へのテスト識別子による選択は、全件を走らせずに process を起こさないまま異常で終えること</summary>
    [Test]
    public async Task A_vstest_run_asked_to_select_tests_starts_nothing()
    {
        var launch = new NativeTestLaunch(
            NativeRunner.Vstest,
            "/nonexistent/T.csproj",
            "/nonexistent/bin/T.dll",
            "Debug"
        );

        var run = await new NativeTestRuns().RunAsync(
            launch,
            ["a"],
            "/nonexistent/results",
            null,
            new RunLimits(Budget),
            CancellationToken.None
        );

        await Assert.That(run.Completion).IsTypeOf<NativeTestCompletion.Abnormal>();
        await Assert.That(run.ExitCode).IsNull();
    }

    /// <summary>指定の終了コードで終わった子 process</summary>
    private static ChildExit Exit(int? exitCode) => new(exitCode, null, false, null, "", 1);
}
