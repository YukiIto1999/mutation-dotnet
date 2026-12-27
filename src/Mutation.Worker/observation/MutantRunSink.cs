using Mutation.Protocol;
using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>変異検査の実行で、要求したテストの開始・成功・失敗・skip とテスト結果の外の異常を捉える xunit v2 の受け口</summary>
/// <param name="accessor">変異 assembly の切替クラスへの操作</param>
/// <param name="observation">観測を記録する先</param>
/// <param name="failFast">最初の失敗で実行を打ち切るか</param>
public sealed class MutantRunSink(
    SwitchAccessor accessor,
    RunObservation observation,
    bool failFast
) : IMessageSink
{
    /// <summary>assembly 実行の完了を伝える合図</summary>
    /// <remarks>打ち切りを求めた後も assembly の終了まで待ち、後片付けが次の変異の実行と重ならないようにする</remarks>
    public ManualResetEventSlim Finished { get; } = new(false);

    /// <inheritdoc />
    public bool OnMessage(IMessageSinkMessage message)
    {
        switch (message)
        {
            case ITestStarting starting:
                observation.Start(starting.TestCase.UniqueID);
                accessor.TakeHitCount();
                break;
            case ITestPassed passed:
                observation.Pass(passed.TestCase.UniqueID);
                break;
            case ITestFailed failed:
                observation.Fail(
                    failed.TestCase.UniqueID,
                    failed.Test.DisplayName,
                    failed.Messages.Any(m =>
                        m.Contains(InjectionContract.HitLimitMarker, StringComparison.Ordinal)
                    )
                );
                // 偽を返すと xunit は以降のテストに取りかからず、assembly の終了を送る
                return !failFast;
            case ITestSkipped skipped:
                observation.Skip(skipped.TestCase.UniqueID);
                break;
            case IFailureInformation failure:
                observation.Fault(XunitFailures.Describe(message, failure));
                break;
            case ITestAssemblyFinished:
                Finished.Set();
                break;
        }

        return true;
    }
}
