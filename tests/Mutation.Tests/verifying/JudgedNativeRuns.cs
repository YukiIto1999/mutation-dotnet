using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>基準走行の判定に渡す実行の記録と判定が未判定であることの確かめ</summary>
internal static class JudgedNativeRuns
{
    /// <summary>未判定の分類名の確認と空でない説明が指定の値を含むことの確認</summary>
    internal static async Task<ReferenceVerdict.Unjudged> ExpectUnjudged(
        ReferenceVerdict? verdict,
        string reason,
        params string[] data
    )
    {
        var unjudged = (ReferenceVerdict.Unjudged)verdict!;
        await Assert.That(unjudged.Reason).IsEqualTo(reason);
        await Assert.That(unjudged.Detail).IsNotEmpty();
        foreach (var value in data)
        {
            await Assert.That(unjudged.Detail).Contains(value);
        }

        return unjudged;
    }

    /// <summary>終了コード 0 で正常に終わった実行</summary>
    internal static NativeTestRun Passed(params NativeTestResult[] results) =>
        Run(new NativeTestCompletion.Passed(), results) with
        {
            ExitCode = 0,
        };

    /// <summary>テストの失敗を終了コードで報せた実行</summary>
    internal static NativeTestRun Failing(int exitCode, params NativeTestResult[] results) =>
        Run(new NativeTestCompletion.TestsFailed(exitCode), results) with
        {
            ExitCode = exitCode,
        };

    /// <summary>終了コードが無く結末と記録だけの実行</summary>
    internal static NativeTestRun Run(
        NativeTestCompletion completion,
        params NativeTestResult[] results
    ) => new(completion, results, null, [], null, "", 0);

    /// <summary>識別子を表示名にも使う一件の記録</summary>
    internal static NativeTestResult Result(string id, NativeTestOutcome outcome) =>
        new(id, id, outcome, outcome.ToString());
}
