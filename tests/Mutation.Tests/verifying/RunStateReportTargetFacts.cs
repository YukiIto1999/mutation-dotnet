using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.RunStateReports;

namespace Mutation.Tests;

/// <summary>判定に至らなかった対象とその理由が二つの報告にどう残るかの検査</summary>
public sealed class RunStateReportTargetFacts
{
    /// <summary>
    /// 入力の置き換わりで判定しなかった変異と対象が報告に残り走行を完了にしないこと
    /// その変異と対象の報告で置き換わった file を先頭の三件と残りの件数で挙げること
    /// </summary>
    [Test]
    public async Task Replaced_inputs_are_named_in_the_mutants_and_the_targets_they_left_unjudged()
    {
        string[] paths = ["/a.dll", "/b.dll", "/c.dll", "/d.dll", "/e.dll"];
        var judged = Target([
            new MutantVerdict.Killed("Calc.Add"),
            new MutantVerdict.Unjudged(new UnjudgedCause.InputsChanged(paths[..3])),
        ]);

        var run = Written(WrittenReports.Run(judged)).Report;
        var failed = Written(
            new MutationRunResult(
                [new TargetOutcome.Failed("Later", new PipelineFailure.InputsChanged(paths), 0)],
                new PhaseTimings(0, 0, 0, 0, 0, 0)
            )
        )
            .Report.GetProperty("run");

        await AssertRunAsync(
            run.GetProperty("run"),
            "unjudged",
            unjudged: 1,
            notRun: 0,
            interrupted: 0,
            contended: 0
        );
        await Assert
            .That(
                run.GetProperty("run")
                    .GetProperty("unjudgedBy")
                    .GetProperty("inputsChanged")
                    .GetInt32()
            )
            .IsEqualTo(1);
        await Assert
            .That(
                run.GetProperty("files")
                    .GetProperty("src/A.cs")
                    .GetProperty("mutants")[1]
                    .GetProperty("statusReason")
                    .GetString()
            )
            .IsEqualTo(
                "Unjudged: these inputs were replaced while the run was judging, so the result would not describe the version the run started from: /a.dll, /b.dll, /c.dll"
            );
        await Assert.That(failed.GetProperty("state").GetString()).IsEqualTo("failed");
        await Assert
            .That(failed.GetProperty("failureReasons").GetProperty("Later").GetString())
            .IsEqualTo("InputsChanged: /a.dll, /b.dll, /c.dll and 2 more");
    }

    /// <summary>取り消しで判定に至らなかった対象の名前が run に残ること</summary>
    [Test]
    public async Task Targets_abandoned_by_the_interruption_are_named_in_the_run_record()
    {
        var result = new MutationRunResult(
            [
                new TargetOutcome.Completed(Target([new MutantVerdict.Killed("Calc.Add")])),
                new TargetOutcome.Failed("Later", new PipelineFailure.Interrupted(), 0),
            ],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );

        var (report, timings) = Written(result);

        await Assert
            .That(report.GetProperty("run").GetProperty("state").GetString())
            .IsEqualTo("interrupted");
        await Assert
            .That(
                report
                    .GetProperty("run")
                    .GetProperty("interruptedTargets")
                    .EnumerateArray()
                    .Select(e => e.GetString()!)
                    .ToArray()
            )
            .IsEquivalentTo(["Later"]);
        await Assert
            .That(
                timings
                    .GetProperty("targets")
                    .EnumerateArray()
                    .Last()
                    .GetProperty("reason")
                    .GetString()
            )
            .IsEqualTo("Interrupted");
    }

    /// <summary>取り消しではない失敗で判定に至らなかった対象が run を failed かつ complete でないものにし名前を failedTargets に残すこと</summary>
    [Test]
    public async Task Targets_that_failed_before_judgement_are_named_and_the_run_is_not_complete()
    {
        var result = new MutationRunResult(
            [
                new TargetOutcome.Completed(Target([new MutantVerdict.Killed("Calc.Add")])),
                new TargetOutcome.Failed(
                    "Broken",
                    new PipelineFailure.BuildFailed("error CS0001"),
                    0
                ),
            ],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );

        var (report, timings) = Written(result);

        foreach (var run in new[] { report.GetProperty("run"), timings.GetProperty("run") })
        {
            await Assert.That(run.GetProperty("state").GetString()).IsEqualTo("failed");
            await Assert.That(run.GetProperty("complete").GetBoolean()).IsFalse();
            await Assert
                .That(
                    run.GetProperty("failedTargets")
                        .EnumerateArray()
                        .Select(e => e.GetString()!)
                        .ToArray()
                )
                .IsEquivalentTo(["Broken"]);
            await Assert.That(run.GetProperty("interruptedTargets").GetArrayLength()).IsEqualTo(0);
        }

        await Assert
            .That(
                timings
                    .GetProperty("targets")
                    .EnumerateArray()
                    .Last()
                    .GetProperty("reason")
                    .GetString()
            )
            .IsEqualTo("BuildFailed");
        await Assert
            .That(
                report
                    .GetProperty("run")
                    .GetProperty("failureReasons")
                    .GetProperty("Broken")
                    .GetString()
            )
            .IsEqualTo("BuildFailed: error CS0001");
    }
}
