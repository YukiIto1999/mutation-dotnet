using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;

namespace Mutation.Worker;

/// <summary>VSTest adapter からの実行報告の共通の受け口</summary>
public abstract class VstestRecorder : IFrameworkHandle
{
    /// <inheritdoc />
    public bool EnableShutdownAfterTestRun { get; set; }

    /// <summary>VSTest の結果の種別から結果の種別への写像</summary>
    /// <param name="outcome">adapter が報告した結果</param>
    /// <returns>
    /// 成功・失敗・skip
    /// None と NotFound は結果を得られなかったものとして不在
    /// </returns>
    public static TestResultKind? State(TestOutcome outcome) =>
        outcome switch
        {
            TestOutcome.Passed => TestResultKind.Passed,
            TestOutcome.Failed => TestResultKind.Failed,
            TestOutcome.Skipped => TestResultKind.Skipped,
            _ => null,
        };

    /// <inheritdoc />
    public abstract void RecordStart(TestCase testCase);

    /// <inheritdoc />
    public abstract void RecordResult(TestResult testResult);

    /// <inheritdoc />
    public void RecordEnd(TestCase testCase, TestOutcome outcome) { }

    /// <inheritdoc />
    public void RecordAttachments(IList<AttachmentSet> attachmentSets) { }

    /// <inheritdoc />
    public int LaunchProcessWithDebuggerAttached(
        string filePath,
        string? workingDirectory,
        string? arguments,
        IDictionary<string, string?>? environmentVariables
    ) => throw new NotSupportedException("debugger 起動には応じない");

    /// <inheritdoc />
    /// <remarks>Error の message は adapter がテスト結果の外で異常を報告したものとして記録</remarks>
    public void SendMessage(TestMessageLevel testMessageLevel, string? message)
    {
        if (testMessageLevel >= TestMessageLevel.Warning && message is not null)
        {
            Console.Error.WriteLine(message);
        }

        if (testMessageLevel == TestMessageLevel.Error)
        {
            Fault($"adapter が error を報告した: {message}");
        }
    }

    /// <summary>テスト結果の外で adapter が報告した異常の記録</summary>
    /// <param name="reason">異常の内容</param>
    protected abstract void Fault(string reason);
}
