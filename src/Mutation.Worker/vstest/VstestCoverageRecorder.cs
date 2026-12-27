using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Mutation.Platform;

namespace Mutation.Worker;

/// <summary>baseline 実行でテストごとの結果と被覆を台帳へ流す VSTest の受け口</summary>
/// <param name="ledger">結果と被覆を集める台帳</param>
public sealed class VstestCoverageRecorder(BaselineLedger ledger) : VstestRecorder
{
    /// <inheritdoc />
    public override void RecordStart(TestCase testCase) =>
        ledger.Start(VstestTestHost.Id(testCase));

    /// <inheritdoc />
    public override void RecordResult(TestResult testResult) =>
        ledger.Settle(
            VstestTestHost.Id(testResult.TestCase),
            testResult.Duration.TotalMilliseconds,
            State(testResult.Outcome),
            testResult.Outcome == TestOutcome.Failed
                ? TestFailureText.Of(
                    "failed",
                    null,
                    testResult.ErrorMessage,
                    testResult.ErrorStackTrace
                )
                : null
        );

    /// <inheritdoc />
    protected override void Fault(string reason) => ledger.Fault(reason);
}
