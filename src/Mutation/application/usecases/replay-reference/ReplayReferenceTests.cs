using Mutation.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>単体ソースの基準実行を同じ対象のテスト結果として使えない理由</summary>
    /// <param name="request">集約する場合の worker の観測を持つ入力</param>
    /// <param name="launch">元のソースのビルドで得たテストの起動条件</param>
    /// <param name="baseline">元のソースから得た native テスト結果</param>
    /// <param name="expected">単独の reference で明示したテストの TRX 識別子</param>
    /// <param name="positions">元の名簿との一致を確認した TRX 識別子から worker の位置への対応</param>
    /// <returns>未判定の理由か不在</returns>
    private ReferenceVerdict.Unjudged? BaselineProblem(ReferenceRequest request, NativeTestLaunch launch, NativeTestRun baseline, IReadOnlyCollection<string>? expected, out IReadOnlyDictionary<string, int>? positions)
    {
        positions = null;
        var problem = ReferenceJudgement.BaselineProblem(baseline, expected);
        var observed = request.ObservedTests;
        if (problem is not null || observed.Count == 0)
        {
            return problem;
        }

        if (observed.Count != baseline.Results.Count || observed.Any(test => !test.BaselinePassed))
        {
            return new ReferenceVerdict.Unjudged("worker-baseline-mismatch",
                $"worker の元のテスト {observed.Count} 件の成功記録と native の成功 {baseline.Results.Count} 件が一致しない");
        }

        if (!launch.SelectsByUid)
        {
            return null;
        }

        var uids = new string[observed.Count];
        for (var i = 0; i < uids.Length; i++)
        {
            if (observed[i].Id is not { } uid)
            {
                return new ReferenceVerdict.Unjudged("worker-baseline-identity", "worker のテスト識別子の欠落");
            }
            uids[i] = uid;
        }
        if (tests.ExpectedTestIds(launch, uids).IsFailed(out var unmapped, out var ids))
        {
            return new ReferenceVerdict.Unjudged("worker-baseline-identity", unmapped.Failure.Detail);
        }
        if (ids.Count != baseline.Results.Count || !baseline.Results.All(test => ids.ContainsKey(test.TestId)))
        {
            return new ReferenceVerdict.Unjudged("worker-baseline-mismatch", "元の worker と native 実行のテスト識別子の集合が異なる");
        }
        positions = ids;
        return null;
    }

    /// <summary>テストの実行一回</summary>
    private Task<NativeTestRun> RunTestsAsync(
        ReferenceRequest request,
        NativeTestLaunch launch,
        string phase,
        CancellationToken cancellation
    ) =>
        tests.RunAsync(
            launch,
            request.TestUids,
            Path.Combine(BuildEvidence(request, phase), "results"),
            request.DiagnosticOutput is null ? null : Path.Combine(request.Output, "reference", "evidence", phase, "results"),
            request.Timeout,
            cancellation
        );

}
