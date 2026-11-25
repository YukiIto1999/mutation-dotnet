using TypeModeling.Domain;
using Mutation.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>TRX の testId がテスト UID だけから決まると確認できる起動か</summary>
    /// <remarks>MTP の起動で、テスト出力の TRX 拡張が UID からの導出を確認した版のときだけ真。testId の一致が UID の一致を意味する</remarks>
    /// <param name="launch">テストの起動の特定</param>
    /// <returns>確認できれば真</returns>
    internal bool ProvesTestIdentity(NativeTestLaunch launch) =>
        launch.SelectsByUid && !tests.ExpectedTestIds(launch, []).IsFailed(out _, out _);

    /// <summary>発見済みの各 UID に確認済みの TRX 拡張が記録する testId と、その UID の位置</summary>
    internal Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(NativeTestLaunch launch, IReadOnlyList<string> uids) =>
        tests.ExpectedTestIds(launch, uids);

    /// <summary>配備済みのテスト実行体の、元の名簿を決める新規 process での全件実行</summary>
    /// <remarks>切替 DLL を使わない対象で worker の代わりに使う独立な対照。作業領域を作らず、元の build の出力をそのまま起動する</remarks>
    /// <param name="launch">元の build のテストの起動の特定</param>
    /// <param name="resultsDirectory">テスト基盤が結果 file を書く directory</param>
    /// <param name="publishedDirectory">TRX の公開先。未指定時は実行先に全件を保存</param>
    /// <param name="timeout">process の期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の観測</returns>
    internal Task<NativeTestRun> RunDeployedAsync(
        NativeTestLaunch launch,
        string resultsDirectory,
        string? publishedDirectory,
        TimeSpan timeout,
        CancellationToken cancellation
    ) =>
        tests.RunAsync(launch, [], resultsDirectory, publishedDirectory, timeout, cancellation);

    /// <summary>単体ソースの基準実行を同じ対象のテスト結果として使えない理由</summary>
    /// <param name="request">集約する場合の元の名簿の観測を持つ入力</param>
    /// <param name="launch">元のソースのビルドで得たテストの起動条件</param>
    /// <param name="baseline">元のソースから得た native テスト結果</param>
    /// <param name="expected">単独の reference で明示したテストの TRX 識別子</param>
    /// <param name="positions">元の名簿との一致を確認した TRX 識別子から元の名簿の位置への対応</param>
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

        var deployed = observed[0].NativeId is not null;
        var mismatch = deployed ? "deployed-baseline-mismatch" : "worker-baseline-mismatch";

        if (observed.Count != baseline.Results.Count || observed.Any(test => !test.BaselinePassed))
        {
            return new ReferenceVerdict.Unjudged(mismatch,
                $"元の名簿 {observed.Count} 件の成功記録と単体ビルドの成功 {baseline.Results.Count} 件が一致しない");
        }

        if (!launch.SelectsByUid)
        {
            return deployed ? new ReferenceVerdict.Unjudged("deployed-baseline-identity", "単体ビルドの起動条件で元の UID を検証できない") : null;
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
        if (!MatchesObserved(ids, baseline.Results, observed, deployed))
        {
            return new ReferenceVerdict.Unjudged(mismatch, "元の名簿と単体ビルドのテスト識別子または名前が異なる");
        }
        positions = ids;
        return null;
    }

    /// <summary>単体ビルドの結果が元の UID 集合と一致するか。元版同士がともに native なら表示名も照合する</summary>
    private static bool MatchesObserved(Dictionary<string, int> ids, IReadOnlyList<NativeTestResult> results, IReadOnlyList<TestCaseInfo> observed, bool deployed) =>
        ids.Count == results.Count && results.All(test =>
            ids.TryGetValue(test.TestId, out var position) && (!deployed || observed[position].DisplayName == test.Name));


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
