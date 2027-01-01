using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>テスト発見の結果と発見中に基盤が報告した異常を集める受け口</summary>
public sealed class DiscoverySink : IMessageSink
{
    /// <summary>発見した test case の控え</summary>
    private readonly List<ITestCase> testCases = [];

    /// <summary>発見中に観測した異常の控え</summary>
    private readonly List<string> faults = [];

    /// <summary>発見済みのテストの列</summary>
    public IReadOnlyList<ITestCase> TestCases => testCases;

    /// <summary>発見中に基盤が報告した異常(テストの欠落を伴う可能性)</summary>
    public IReadOnlyList<string> Faults => faults;

    /// <summary>発見の完了を伝える合図</summary>
    public ManualResetEventSlim Finished { get; } = new(false);

    /// <inheritdoc />
    public bool OnMessage(IMessageSinkMessage message)
    {
        switch (message)
        {
            case ITestCaseDiscoveryMessage discovery:
                testCases.Add(discovery.TestCase);
                break;
            case IFailureInformation failure:
                faults.Add(XunitFailures.Describe(message, failure));
                break;
            case IDiscoveryCompleteMessage:
                Finished.Set();
                break;
        }

        return true;
    }
}
