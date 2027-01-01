using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>発見済みの各 UID について native 実行の結果が記録する識別子とその UID の位置</summary>
    internal Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    ) => tests.ExpectedTestIds(launch, uids);

    /// <summary>元の名簿を決めるために新規 process で行う配備済みのテスト実行体の全件実行</summary>
    /// <remarks>
    /// 切替 DLL を使わない対象で worker の代わりに使う独立な対照
    /// 作業領域を作らず元の build の出力をそのまま起動する方式
    /// </remarks>
    /// <param name="launch">元の build のテストの起動の特定</param>
    /// <param name="selection">
    /// 全件の代わりに走らせるテストの識別子(空なら全件)
    /// trait で除いたテストがあるときは発見した名簿
    /// </param>
    /// <param name="resultsDirectory">テスト基盤が結果 file を書く directory</param>
    /// <param name="publishedDirectory">VSTest の TRX の公開先(未指定時は実行先に全件を保存)</param>
    /// <param name="limits">process を止める上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の観測</returns>
    internal Task<NativeTestRun> RunDeployedAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> selection,
        string resultsDirectory,
        string? publishedDirectory,
        RunLimits limits,
        CancellationToken cancellation
    ) =>
        tests.RunAsync(
            launch,
            selection,
            resultsDirectory,
            publishedDirectory,
            limits,
            cancellation
        );

    /// <summary>単体ソースの基準実行を同じ対象のテスト結果として使えない理由</summary>
    /// <remarks>
    /// 元の名簿との対応は表示名では決めず起動条件から導出を確認できた識別子の一対一の一致だけで決定
    /// 配備済みの native の名簿と VSTest の adapter から導出した対応では対応した組の表示名の一致も必要
    /// MTP の worker の名簿では識別子だけを照合
    /// 導出を確認できない起動では worker の名簿に対応させず単体の結果を別のテストとして記録
    /// 導出を確認できた起動で一致しなければ最初の相違を示して未判定
    /// </remarks>
    /// <param name="runs">テストの識別子の導出</param>
    /// <param name="observed">集約する場合の元の名簿の観測(集約しなければ空)</param>
    /// <param name="launch">元のソースのビルドで得たテストの起動条件</param>
    /// <param name="baseline">元のソースから得た native テスト結果</param>
    /// <param name="expected">単独の reference で明示したテストの結果の識別子</param>
    /// <param name="positions">元の名簿との一致を確認した結果の識別子から元の名簿の位置への対応</param>
    /// <returns>未判定の理由か不在</returns>
    internal static ReferenceVerdict.Unjudged? BaselineProblem(
        INativeTestRuns runs,
        IReadOnlyList<TestCaseInfo> observed,
        NativeTestLaunch launch,
        NativeTestRun baseline,
        IReadOnlySet<string>? expected,
        out IReadOnlyDictionary<string, int>? positions
    )
    {
        positions = null;
        var problem = ReferenceJudgement.BaselineProblem(baseline, expected);
        if (problem is not null || observed.Count == 0)
        {
            return problem;
        }

        var deployed = observed[0].NativeId is not null;
        var mismatch = deployed ? "deployed-baseline-mismatch" : "worker-baseline-mismatch";

        if (observed.Count != baseline.Results.Count)
        {
            return new ReferenceVerdict.Unjudged(
                mismatch,
                $"元の名簿 {observed.Count} 件と単体ビルドの成功 {baseline.Results.Count} 件が一致しない"
            );
        }

        var uids = observed
            .TakeWhile(test => test.Id is not null)
            .Select(test => test.Id!)
            .ToArray();
        var derived = runs.RosterTestIds(launch, uids);
        if (!derived.HasValue)
        {
            return deployed
                ? new ReferenceVerdict.Unjudged(
                    "deployed-baseline-identity",
                    "単体ビルドの起動条件で元の UID を検証できない"
                )
                : null;
        }
        if (uids.Length < observed.Count)
        {
            return new ReferenceVerdict.Unjudged(
                "worker-baseline-identity",
                "worker のテスト識別子の欠落"
            );
        }
        if (derived.Value.IsFailed(out var unmapped, out var ids))
        {
            return new ReferenceVerdict.Unjudged(
                "worker-baseline-identity",
                unmapped.Failure.Detail
            );
        }
        if (
            Divergence(ids, baseline.Results, observed, deployed || !launch.SelectsByUid) is
            { } divergence
        )
        {
            return new ReferenceVerdict.Unjudged(mismatch, divergence);
        }
        positions = ids;
        return null;
    }

    /// <summary>単体ビルドの結果と元の名簿の UID 集合の一対一の一致を妨げる最初の相違</summary>
    /// <remarks>
    /// 対応は識別子だけで決定
    /// 表示名は対応が決まった組の検証にだけ使用
    /// 同じ識別子を二度記録した結果は件数が合っても別の UID の欠落を隠すので不一致
    /// </remarks>
    /// <param name="ids">記録される識別子から元の名簿の位置への対応</param>
    /// <param name="results">単体ビルドの記録</param>
    /// <param name="observed">元の名簿</param>
    /// <param name="names">
    /// 対応した組の表示名の一致も求めるかを示す値
    /// 配備済みの native の名簿の場合と VSTest の adapter から導出した対応の場合に真
    /// </param>
    /// <returns>相違の説明(一致すれば不在)</returns>
    private static string? Divergence(
        Dictionary<string, int> ids,
        IReadOnlyList<NativeTestResult> results,
        IReadOnlyList<TestCaseInfo> observed,
        bool names
    )
    {
        const string Identifiers = "元の名簿と単体ビルドのテスト識別子が異なる";
        if (ids.Count != results.Count)
        {
            return Identifiers;
        }

        var recorded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var test in results)
        {
            if (!recorded.Add(test.TestId) || !ids.TryGetValue(test.TestId, out var position))
            {
                return Identifiers;
            }
            if (names && observed[position].DisplayName != test.Name)
            {
                return $"同じ識別子 {test.TestId} のテストの表示名が元の名簿の「{observed[position].DisplayName}」と単体ビルドの「{test.Name}」で異なる";
            }
        }
        return null;
    }

    /// <summary>次の変異と共有する作業領域でのテストの実行と実行が残した状態の除去</summary>
    /// <remarks>
    /// 実行が足した file と directory の削除
    /// 既存の file を書き換えたか消していれば作業領域を原本から写し直す処理
    /// 削除と写し直しはどちらも次の変異のテストが前の実行の状態を読まないための処理
    /// 写し直した後の次の build は非増分
    /// </remarks>
    private async Task<NativeTestRun> RunSettledAsync(
        ReferenceRequest request,
        ReferenceLayout layout,
        NativeTestLaunch launch,
        string phase,
        long? memoryLimitBytes,
        CancellationToken cancellation
    )
    {
        var mark = workspaces.Mark(layout);
        try
        {
            return await RunTestsAsync(request, launch, phase, memoryLimitBytes, cancellation)
                .ConfigureAwait(false);
        }
        finally
        {
            if (workspaces.Settle(layout, mark) is not null)
            {
                // 写し直せなければ次の変異の編集の適用に失敗してその変異は未判定
                _ = workspaces.Materialize(layout);
            }
        }
    }

    /// <summary>テストの実行一回</summary>
    /// <remarks>
    /// 常駐メモリの上限は元の build の実行の実測から決めて変異の実行にだけ適用
    /// 元の build の実行では上限を課さず常駐メモリの最大を測定
    /// </remarks>
    private Task<NativeTestRun> RunTestsAsync(
        ReferenceRequest request,
        NativeTestLaunch launch,
        string phase,
        long? memoryLimitBytes,
        CancellationToken cancellation
    ) =>
        tests.RunAsync(
            launch,
            request.TestUids.Count > 0 ? request.TestUids : request.RosterSelection ?? [],
            Path.Combine(BuildEvidence(request, phase), "results"),
            request.DiagnosticOutput is null
                ? null
                : Path.Combine(request.Output, "reference", "evidence", phase, "results"),
            new RunLimits(request.Timeout, memoryLimitBytes),
            cancellation
        );
}
