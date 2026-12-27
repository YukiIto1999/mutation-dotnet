using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>変異検査の実行で、要求したテストの開始・成功・失敗・skip と adapter の異常を捉える VSTest の受け口</summary>
/// <remarks>adapter の Cancel は engine の停止待ちが長く状態も汚すため、最初の失敗の後も全テストの結果を記録する</remarks>
/// <param name="accessor">変異 assembly の切替クラスへの操作</param>
/// <param name="observation">観測を記録する先</param>
public sealed class VstestRunRecorder(SwitchAccessor accessor, RunObservation observation)
    : VstestRecorder
{
    /// <inheritdoc />
    public override void RecordStart(TestCase testCase)
    {
        observation.Start(VstestTestHost.Id(testCase));
        accessor.TakeHitCount();
    }

    /// <inheritdoc />
    public override void RecordResult(TestResult testResult)
    {
        var testId = VstestTestHost.Id(testResult.TestCase);
        switch (State(testResult.Outcome))
        {
            case TestResultKind.Passed:
                observation.Pass(testId);
                break;
            case TestResultKind.Failed:
                observation.Fail(
                    testId,
                    testResult.TestCase.DisplayName,
                    (testResult.ErrorMessage ?? "").Contains(
                        InjectionContract.HitLimitMarker,
                        StringComparison.Ordinal
                    )
                        || (testResult.ErrorStackTrace ?? "").Contains(
                            InjectionContract.HitLimitMarker,
                            StringComparison.Ordinal
                        )
                );
                break;
            case TestResultKind.Skipped:
                observation.Skip(testId);
                break;
            default:
                observation.Start(testId);
                break;
        }
    }

    /// <inheritdoc />
    protected override void Fault(string reason) => observation.Fault(reason);
}
