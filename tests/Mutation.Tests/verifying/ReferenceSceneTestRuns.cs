using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>最後に build した変異ごとのテストの実行と、UID から結果の識別子への対応を演じる port</summary>
internal sealed partial class ReferenceScene
{
    /// <summary>全件成功の実行</summary>
    /// <param name="ids">記録したテストの識別子</param>
    /// <returns>終了コード 0 の実行</returns>
    public static NativeTestRun Passing(params string[] ids) =>
        Run(
            new NativeTestCompletion.Passed(),
            [.. ids.Select(id => Recorded(id, NativeTestOutcome.Passed))]
        );

    /// <summary>一件が失敗した実行</summary>
    /// <param name="failed">失敗したテストの識別子</param>
    /// <param name="passed">成功したテストの識別子</param>
    /// <returns>終了コード 1 の実行</returns>
    public static NativeTestRun Failing(string failed, params string[] passed) =>
        Run(
            new NativeTestCompletion.TestsFailed(1),
            [
                Recorded(failed, NativeTestOutcome.Failed),
                .. passed.Select(id => Recorded(id, NativeTestOutcome.Passed)),
            ]
        );

    /// <inheritdoc/>
    public Task<NativeTestRun> RunAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids,
        string resultsDirectory,
        string? publishedDirectory,
        RunLimits limits,
        CancellationToken cancellation
    )
    {
        Runs.Add((built, uids, resultsDirectory, publishedDirectory));
        OnRun(built);
        return Task.FromResult(Outcomes.GetValueOrDefault(built) ?? Passing(TestId));
    }

    /// <inheritdoc/>
    public Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    ) =>
        UnmappedIds is { } failure
            ? Result.Failed(failure)
            : Result.Succeeded(
                uids.Select((uid, index) => (uid, index))
                    .ToDictionary(pair => pair.uid, pair => pair.index, StringComparer.Ordinal)
            );

    /// <inheritdoc/>
    public Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    ) => Roster;

    /// <summary>結末と記録からの実行</summary>
    private static NativeTestRun Run(NativeTestCompletion completion, NativeTestResult[] results) =>
        new(
            completion,
            results,
            completion is NativeTestCompletion.TestsFailed failed ? failed.ExitCode : 0,
            [],
            null,
            "",
            0
        );

    /// <summary>識別子を表示名にも使う一件の記録</summary>
    private static NativeTestResult Recorded(string id, NativeTestOutcome outcome) =>
        new(id, id, outcome, outcome.ToString());
}
