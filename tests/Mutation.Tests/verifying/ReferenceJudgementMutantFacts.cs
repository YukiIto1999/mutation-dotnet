using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.JudgedNativeRuns;

namespace Mutation.Tests;

/// <summary>新規 process での変異の実行が、検出か生存かを記録したテストの結果から決めることの検査</summary>
public sealed class ReferenceJudgementMutantFacts
{
    /// <summary>失敗したテストの記録がある変異だけを検出にし、元の名簿にあるテストを検出したテストとして優先すること</summary>
    [Test]
    public async Task Failures_kill_only_when_a_failed_test_is_recorded()
    {
        var baseline = Passed(
            Result("one", NativeTestOutcome.Passed),
            Result("two", NativeTestOutcome.Passed)
        );
        var failedOne = Result("one", NativeTestOutcome.Failed);
        var two = Result("two", NativeTestOutcome.Passed);

        var killed = (ReferenceVerdict.Killed)
            ReferenceJudgement.Judge(baseline, Failing(2, failedOne, two), null);
        await Assert.That(killed.By.SequenceEqual([failedOne])).IsTrue();

        var aborted = Failing(2, failedOne, Result("two", NativeTestOutcome.Abnormal));
        await ExpectUnjudged(
            ReferenceJudgement.Judge(baseline, aborted, null),
            "mutant-abnormal-outcome"
        );
        var stranger = Failing(2, failedOne, two, Result("fresh", NativeTestOutcome.Failed));
        await Assert
            .That(
                (
                    (ReferenceVerdict.Killed)ReferenceJudgement.Judge(baseline, stranger, null)
                ).By.SequenceEqual([failedOne])
            )
            .IsTrue();
        var silent = Failing(2, Result("one", NativeTestOutcome.Passed), two);
        await ExpectUnjudged(
            ReferenceJudgement.Judge(baseline, silent, null),
            "failure-not-attributable"
        );
    }

    /// <summary>正常に終わった変異の実行でも、成功しなかったテストがあるかテストが無ければ生存にせず、該当するテストを示すこと</summary>
    [Test]
    public async Task Survival_requires_tests_that_all_pass()
    {
        var one = Result("one", NativeTestOutcome.Passed);
        var two = Result("two", NativeTestOutcome.Passed);
        var baseline = Passed(one, two);

        await Assert
            .That(ReferenceJudgement.Judge(baseline, Passed(one, two), null))
            .IsEqualTo(new ReferenceVerdict.Survived(2));
        await ExpectUnjudged(
            ReferenceJudgement.Judge(
                baseline,
                Passed(one, Result("two", NativeTestOutcome.Failed)),
                null
            ),
            "mutant-inconsistent",
            "0"
        );
        await ExpectUnjudged(ReferenceJudgement.Judge(baseline, Passed(), null), "mutant-no-test");
        var changed = await ExpectUnjudged(
            ReferenceJudgement.Judge(
                baseline,
                Passed(one, Result("two", NativeTestOutcome.Skipped)),
                null
            ),
            "outcome-changed",
            "two"
        );
        await Assert.That(changed.Detail).DoesNotContain("one");
    }
}
