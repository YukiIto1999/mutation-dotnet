using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>新規 process での基準走行の判定に必要な証拠の検査</summary>
public sealed class ReferenceJudgementFacts
{
    /// <summary>元から失敗したテストを検出へ数えないこと</summary>
    [Test]
    public async Task Preexisting_failure_does_not_kill()
    {
        var failed = TestResult("broken", NativeTestOutcome.Failed);
        var passing = TestResult("green", NativeTestOutcome.Passed);
        var baseline = Run(new NativeTestCompletion.TestsFailed(1), failed, passing);
        var mutant = Run(new NativeTestCompletion.TestsFailed(1), failed, TestResult("green", NativeTestOutcome.Failed));
        var actual = (ReferenceVerdict.Unjudged)ReferenceJudgement.Judge(baseline, mutant, null);
        await Assert.That(actual.Reason).IsEqualTo("baseline-failures");
    }

    /// <summary>異常終了した test host の失敗を検出へ数えないこと</summary>
    [Test]
    public async Task Crashed_host_cannot_supply_a_kill()
    {
        var baseline = Run(new NativeTestCompletion.Passed(), TestResult("one", NativeTestOutcome.Passed));
        var mutant = Run(new NativeTestCompletion.Abnormal("exit 23"), TestResult("one", NativeTestOutcome.Failed));
        await Assert.That(ReferenceJudgement.Judge(baseline, mutant, null)).IsTypeOf<ReferenceVerdict.Unjudged>();
    }

    /// <summary>指定した UID 以外が実行されたときに失敗があっても検出へ数えないこと</summary>
    [Test]
    public async Task Exact_selection_disagreement_cannot_supply_a_kill()
    {
        var baseline = Run(new NativeTestCompletion.Passed(), TestResult("one", NativeTestOutcome.Passed));
        var mutant = Run(
            new NativeTestCompletion.TestsFailed(2),
            TestResult("one", NativeTestOutcome.Failed),
            TestResult("unexpected", NativeTestOutcome.Passed)
        );
        var actual = (ReferenceVerdict.Unjudged)ReferenceJudgement.Judge(baseline, mutant, new HashSet<string> { "one" });
        await Assert.That(actual.Reason).IsEqualTo("uid-selection-mismatch");
    }

    /// <summary>正常な終了でも元のテストが一件欠ければ生存を確定しないこと</summary>
    [Test]
    public async Task Incomplete_roster_cannot_supply_a_survival()
    {
        var one = TestResult("one", NativeTestOutcome.Passed);
        var baseline = Run(new NativeTestCompletion.Passed(), one, TestResult("two", NativeTestOutcome.Passed));
        var mutant = Run(new NativeTestCompletion.Passed(), one);
        var actual = (ReferenceVerdict.Unjudged)ReferenceJudgement.Judge(baseline, mutant, null);
        await Assert.That(actual.Reason).IsEqualTo("roster-mismatch");
    }

    private static NativeTestRun Run(NativeTestCompletion completion, params NativeTestResult[] results) =>
        new(completion, results, completion is NativeTestCompletion.TestsFailed failure ? failure.ExitCode : 0, [], null, "", 0);

    private static NativeTestResult TestResult(string id, NativeTestOutcome outcome) => new(id, id, outcome, outcome.ToString());
}
