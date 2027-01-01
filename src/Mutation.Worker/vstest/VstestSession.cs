using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;

namespace Mutation.Worker;

/// <summary>VSTest adapter へ渡す文脈の一式(framework 内並列は無効の形)</summary>
public static class VstestSession
{
    /// <summary>adapter の実行 directory と結果 directory を置く場所を CLI が伝える環境変数</summary>
    /// <remarks>
    /// 証明付き共有実行は一時 directory の一覧を状態として見張るので adapter が実行の要求ごとに作る結果 directory の置き場所はその外
    /// 指定が無ければ adapter の既定
    /// </remarks>
    public const string RunDirectoryVariable = "MUTATION_RUNNER_DIRECTORY";

    /// <summary>CLI が伝えた adapter の実行 directory(無ければ不在)</summary>
    private static readonly string? RunDirectory = Environment.GetEnvironmentVariable(
        RunDirectoryVariable
    )
        is { Length: > 0 } directory
        ? directory
        : null;

    /// <summary>
    /// framework 内並列を無効にする固定 run settings
    /// 実行 directory の指定があれば結果 directory もそこに置く設定
    /// </summary>
    private static readonly string NoParallelSettingsXml = $"""
        <RunSettings>
          <RunConfiguration>
            <DisableParallelization>true</DisableParallelization>
            <MaxCpuCount>1</MaxCpuCount>
            {(
            RunDirectory is null
                ? ""
                : $"<ResultsDirectory>{System.Security.SecurityElement.Escape(RunDirectory)}</ResultsDirectory>"
        )}
          </RunConfiguration>
          <NUnit>
            <NumberOfTestWorkers>0</NumberOfTestWorkers>
          </NUnit>
          <MSTest>
            <Parallelize>
              <Workers>1</Workers>
            </Parallelize>
          </MSTest>
        </RunSettings>
        """;

    /// <summary>発見と実行に使う共通の文脈</summary>
    /// <returns>並列無効の設定を持つ文脈</returns>
    public static IRunContext Context() => new AdapterContext();

    /// <summary>adapter の警告以上だけを stderr へ流す受け口</summary>
    public static IMessageLogger Logger { get; } = new StderrLogger();

    /// <summary>発見された test case を集める受け口</summary>
    public sealed class CaseSink : ITestCaseDiscoverySink
    {
        /// <summary>発見した test case の控え</summary>
        private readonly List<TestCase> cases = [];

        /// <summary>発見された test case の列</summary>
        public IReadOnlyList<TestCase> Cases => cases;

        /// <inheritdoc />
        public void SendTestCase(TestCase discoveredTest) => cases.Add(discoveredTest);
    }

    /// <summary>並列無効の固定設定だけを持つ実行文脈</summary>
    private sealed class AdapterContext : IRunContext
    {
        /// <inheritdoc />
        public IRunSettings? RunSettings { get; } = new FixedSettings();

        /// <inheritdoc />
        public bool KeepAlive => false;

        /// <inheritdoc />
        public bool InIsolation => false;

        /// <inheritdoc />
        public bool IsDataCollectionEnabled => false;

        /// <inheritdoc />
        public bool IsBeingDebugged => false;

        /// <inheritdoc />
        public string? TestRunDirectory => RunDirectory;

        /// <inheritdoc />
        public string? SolutionDirectory => null;

        /// <inheritdoc />
        public ITestCaseFilterExpression? GetTestCaseFilter(
            IEnumerable<string>? supportedProperties,
            Func<string, TestProperty?> propertyProvider
        ) => null;
    }

    /// <summary>並列無効の固定 run settings</summary>
    private sealed class FixedSettings : IRunSettings
    {
        /// <inheritdoc />
        public string SettingsXml => VstestSession.NoParallelSettingsXml;

        /// <inheritdoc />
        public ISettingsProvider? GetSettings(string? settingsName) => null;
    }

    /// <summary>警告以上だけを stderr へ流す受け口</summary>
    private sealed class StderrLogger : IMessageLogger
    {
        /// <inheritdoc />
        public void SendMessage(TestMessageLevel testMessageLevel, string? message)
        {
            if (testMessageLevel >= TestMessageLevel.Warning && message is not null)
            {
                Console.Error.WriteLine(message);
            }
        }
    }
}
