using Mutation.Protocol;

namespace Mutation.Worker;

/// <summary>テスト assembly が使う基盤に応じたホストの選択</summary>
public static class HostSelection
{
    /// <summary>基盤の判別とホストの開設</summary>
    /// <param name="testAssembly">テスト assembly の絶対 path</param>
    /// <param name="mutatedDirectory">変異 assembly の置き場</param>
    /// <param name="targetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="resultsDirectory">テスト実行体が成果物を書く directory</param>
    /// <param name="instruction">
    /// 対象の切替クラスが起動時に従ったはずの指示
    /// 切替コードのない元の assembly を使う対照では不在
    /// </param>
    /// <param name="exclusion">発見した名簿から除くテストの trait の条件</param>
    /// <param name="testingPlatformApplication">この assembly に対応するビルド評価が MTP 実行体と明示したか</param>
    /// <returns>実行準備の整ったホスト</returns>
    public static ITestHost Open(
        string testAssembly,
        string mutatedDirectory,
        string targetAssemblyName,
        string resultsDirectory,
        string? instruction,
        IReadOnlyList<ExcludedTrait> exclusion,
        bool testingPlatformApplication = false
    )
    {
        if (testingPlatformApplication)
        {
            return PlatformTestHost.Open(
                testAssembly,
                mutatedDirectory,
                targetAssemblyName,
                resultsDirectory,
                instruction,
                exclusion
            );
        }

        var directory = Path.GetDirectoryName(testAssembly)!;
        if (File.Exists(Path.Combine(directory, "xunit.core.dll")))
        {
            return XunitTestHost.Open(
                testAssembly,
                mutatedDirectory,
                targetAssemblyName,
                instruction,
                exclusion
            );
        }

        // Test.Sdk は VSTest 用の出力にも MTP assembly と自動 entry point を同梱するため先に見るのは adapter の存在
        if (VstestTestHost.AdapterPath(directory) is { } adapterPath)
        {
            return VstestTestHost.Open(
                testAssembly,
                mutatedDirectory,
                targetAssemblyName,
                adapterPath,
                instruction,
                exclusion
            );
        }

        if (HostEnvironment.IsTestingPlatform(testAssembly))
        {
            return PlatformTestHost.Open(
                testAssembly,
                mutatedDirectory,
                targetAssemblyName,
                resultsDirectory,
                instruction,
                exclusion
            );
        }

        return XunitTestHost.Open(
            testAssembly,
            mutatedDirectory,
            targetAssemblyName,
            instruction,
            exclusion
        );
    }
}
