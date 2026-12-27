using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.JudgedNativeRuns;

namespace Mutation.Tests;

/// <summary>新規 process での基準走行の未判定が、理由の分類名と原因を特定する値を伝えることの検査</summary>
public sealed class ReferenceJudgementReasonFacts
{
    /// <summary>元の実行を基準にできない理由ごとに、分類名と該当するテストか終了コードが残ること</summary>
    [Test]
    public async Task An_unusable_baseline_names_its_reason_and_the_tests_involved()
    {
        var green = Result("green", NativeTestOutcome.Passed);
        var broken = Result("broken", NativeTestOutcome.Failed);
        var skipped = Result("skipped", NativeTestOutcome.Skipped);

        await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Passed(green, broken), null),
            "baseline-inconsistent",
            "0"
        );
        await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Failing(7, green), null),
            "baseline-inconsistent",
            "7"
        );
        await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Passed(), null),
            "baseline-no-passing-test"
        );
        await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Passed(skipped), null),
            "baseline-no-passing-test"
        );

        var failures = await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Failing(2, green, broken), null),
            "baseline-failures",
            "broken"
        );
        await Assert.That(failures.Detail).DoesNotContain("green");
        var abnormal = await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Passed(green, skipped), null),
            "baseline-abnormal-outcome",
            "skipped"
        );
        await Assert.That(abnormal.Detail).DoesNotContain("green");
    }

    /// <summary>指定した識別子と記録が過不足なく一致した実行だけを判定に使うこと</summary>
    [Test]
    public async Task Only_runs_recording_exactly_the_selected_tests_are_judged()
    {
        var one = Result("one", NativeTestOutcome.Passed);
        var two = Result("two", NativeTestOutcome.Passed);
        var three = Result("three", NativeTestOutcome.Passed);
        var selected = new HashSet<string>(["one", "two"]);

        await Assert.That(ReferenceJudgement.BaselineProblem(Passed(one, two), selected)).IsNull();
        await Assert
            .That(ReferenceJudgement.Judge(Passed(one, two), Passed(two, one), selected))
            .IsEqualTo(new ReferenceVerdict.Survived(2));
        await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Passed(one, three), selected),
            "uid-selection-mismatch"
        );
        await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Passed(one), selected),
            "uid-selection-mismatch"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(Passed(one, two), Passed(one, three), selected),
            "uid-selection-mismatch"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(Passed(one, two), Passed(one), selected),
            "uid-selection-mismatch"
        );
    }

    /// <summary>途中で終わった実行の未判定が、元と変異のどちらで何が起きたかを区別すること</summary>
    [Test]
    public async Task Interrupted_runs_name_the_phase_and_the_cause()
    {
        var one = Result("one", NativeTestOutcome.Passed);
        var crashed = Run(new NativeTestCompletion.Abnormal("exit 23"), one);
        var late = Run(new NativeTestCompletion.TimedOut(45), one);
        var bloated = Run(new NativeTestCompletion.MemoryExceeded(3L << 30), one);
        var cancelled = Run(new NativeTestCompletion.Cancelled());

        await ExpectUnjudged(
            ReferenceJudgement.Judge(crashed, Passed(one), null),
            "baseline-abnormal",
            "exit 23"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(late, Passed(one), null),
            "baseline-timeout",
            "45"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(Passed(one), crashed, null),
            "mutant-abnormal",
            "exit 23"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(Passed(one), late, null),
            "mutant-timeout",
            "45"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(bloated, Passed(one), null),
            "baseline-memory",
            "3072 MiB"
        );
        await ExpectUnjudged(
            ReferenceJudgement.Judge(Passed(one), bloated, null),
            "mutant-memory",
            "3072 MiB"
        );
        await ExpectUnjudged(ReferenceJudgement.Judge(Passed(one), cancelled, null), "cancelled");
    }

    /// <summary>該当するテストが多いときは、先頭の十件の名前と識別子を並べ、残りの件数を示すこと</summary>
    [Test]
    public async Task Long_test_lists_show_the_first_ten_and_count_the_rest()
    {
        var failed = "abcdefghijklm"
            .Select(letter => new NativeTestResult(
                $"uid-{letter}",
                $"Name-{letter}",
                NativeTestOutcome.Failed,
                "Failed"
            ))
            .ToArray();
        var firstTen = string.Join(
            ", ",
            failed.Take(10).Select(test => $"{test.Name} [{test.TestId}]")
        );

        var truncated = await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Failing(1, failed), null),
            "baseline-failures",
            firstTen
        );
        await Assert.That(truncated.Detail).DoesNotContain("Name-k");
        await Assert.That(string.Concat(truncated.Detail.Where(char.IsAsciiDigit))).IsEqualTo("3");
        var exact = await ExpectUnjudged(
            ReferenceJudgement.BaselineProblem(Failing(1, failed[..10]), null),
            "baseline-failures"
        );
        await Assert.That(exact.Detail).IsEqualTo(firstTen);
    }
}
