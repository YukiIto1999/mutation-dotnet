using Mutation.Platform;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>baseline 実行でテストごとの結果と被覆を台帳へ流す xunit v2 の受け口</summary>
/// <param name="ledger">結果と被覆を集める台帳</param>
public sealed class CoverageSink(BaselineLedger ledger) : IMessageSink
{
    /// <summary>assembly 実行の完了を伝える合図</summary>
    public ManualResetEventSlim Finished { get; } = new(false);

    /// <inheritdoc />
    public bool OnMessage(IMessageSinkMessage message)
    {
        switch (message)
        {
            case ITestStarting starting:
                ledger.Start(starting.TestCase.UniqueID);
                break;
            case ITestPassed passed:
                ledger.Settle(
                    passed.TestCase.UniqueID,
                    Milliseconds(passed.ExecutionTime),
                    TestResultKind.Passed
                );
                break;
            case ITestFailed failed:
                ledger.Settle(
                    failed.TestCase.UniqueID,
                    Milliseconds(failed.ExecutionTime),
                    TestResultKind.Failed,
                    TestFailureText.Of(
                        "failed",
                        failed.ExceptionTypes.FirstOrDefault(),
                        failed.Messages.FirstOrDefault(),
                        failed.StackTraces.FirstOrDefault()
                    )
                );
                break;
            case ITestSkipped skipped:
                ledger.Settle(skipped.TestCase.UniqueID, 0, TestResultKind.Skipped);
                break;
            case IFailureInformation failure:
                ledger.Fault(XunitFailures.Describe(message, failure));
                break;
            case ITestAssemblyFinished:
                ledger.Finish();
                Finished.Set();
                break;
        }

        return true;
    }

    /// <summary>xunit の秒単位の所要時間の ms への換算</summary>
    private static double Milliseconds(decimal executionTime) => (double)executionTime * 1000.0;
}
