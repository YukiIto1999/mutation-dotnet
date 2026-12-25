using Mutation.Domain;

namespace Mutation.Application;

internal sealed partial class TargetRun
{
    /// <summary>schemata の基準実行を使えない対象の単体検査</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="layout">対象名に対応する保存先</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="artifact">単体検査へ進める候補</param>
    /// <param name="baselineMs">基準実行の所要時間</param>
    /// <param name="failure">実行した基準実行の失敗理由</param>
    /// <param name="original">切替 DLL を使わない対象の元の名簿。worker の観測か配備済みのテストの native 実行で、単体ビルドの native 名簿と照合する</param>
    /// <returns>未判定の schemata 変異を含む単体検査後の対象結果</returns>
    private Task<TargetResult> WithoutBaselineAsync(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target,
        MutatedArtifact artifact,
        double baselineMs,
        PipelineFailure? failure,
        BaselineProfile? original = null
    )
    {
        var verdicts = new Dictionary<MutantId, MutantVerdict>(artifact.Mutants.Count);
        if (artifact.Mutants.Count > 0)
        {
            var pending = new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure(failure switch
            {
                PipelineFailure.WorkerFailed worker => $"schemata baseline: {worker.Reason}",
                PipelineFailure.NoTestsFound noTests => $"schemata baseline: no tests in {noTests.TestAssembly}",
                _ => $"schemata baseline: {failure}",
            }));
            foreach (var mutant in artifact.Mutants)
            {
                verdicts.Add(mutant.Id, pending);
            }
        }

        var fast = new TargetResult(
            layout.TargetName,
            artifact.Mutants,
            verdicts,
            original?.Tests ?? [],
            new TargetTimings(artifact.MutateMs, artifact.CompileMs, baselineMs, 0),
            [],
            0,
            new Dictionary<MutantId, DetectionRow>(),
            target.Selection
        ) { Subject = target.Subject, BaselineFailure = failure };
        return CompleteSourceAsync(session, layout, target, artifact, fast, original);
    }

    /// <summary>単体検査の合流と再利用できない最終結果の保存</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="layout">対象名に対応する保存先</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="artifact">高速経路の生成成果</param>
    /// <param name="fast">単体検査前の対象結果</param>
    /// <param name="baseline">観測済みの高速経路の基準実行</param>
    /// <returns>保存した変異と判定を持つ対象結果</returns>
    private async Task<TargetResult> CompleteSourceAsync(
        PipelineSession session,
        TargetLayout layout,
        PreparedTarget target,
        MutatedArtifact artifact,
        TargetResult fast,
        BaselineProfile? baseline
    )
    {
        var final = await SourceFallback.CompleteAsync(reference, workerRuns, session, target, fast, artifact, baseline).ConfigureAwait(false);
        snapshots.Save(new SnapshotSaveRequest(
            final.Mutants,
            final.Verdicts,
            SnapshotBaseline(final, baseline),
            null,
            target.TestAssemblyPath,
            artifact.MutatedAssemblyPath,
            artifact.CompileErrorIds,
            layout.SnapshotPath
        ));
        return final;
    }

    /// <summary>基準実行の観測を保った単体検査のテスト識別子の追加</summary>
    /// <param name="final">二経路のテストを持つ対象結果</param>
    /// <param name="baseline">観測済みの高速経路の基準実行</param>
    /// <returns>保存するテスト名簿と被覆の観測</returns>
    private static BaselineProfile SnapshotBaseline(TargetResult final, BaselineProfile? baseline)
    {
        var roster = baseline?.Roster;
        if (roster is null || roster.Ids.Count != final.Tests.Count)
        {
            var ids = new string[final.Tests.Count];
            var probes = new long[ids.Length];
            var fastCount = roster?.Ids.Count ?? 0;
            if (roster is not null)
            {
                for (var i = 0; i < fastCount; i++)
                {
                    ids[i] = roster.Ids[i];
                    probes[i] = roster.ProbeCounts[i];
                }
            }
            for (var i = fastCount; i < ids.Length; i++)
            {
                var test = final.Tests[i];
                ids[i] = test.Id ?? test.DisplayName;
            }

            roster = new TestRoster(ids, probes);
        }

        var unknownCoverage = baseline?.Coverage.UnknownMutants;
        if (final.SourceMutantIds is { } source)
        {
            unknownCoverage = unknownCoverage is null ? source : source.Concat(unknownCoverage).ToHashSet();
        }
        var coverage = baseline is null
            ? new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId>(), null)
                { UnknownMutants = final.Mutants.Select(mutant => mutant.Id).ToHashSet() }
            : baseline.Coverage with { UnknownMutants = unknownCoverage };
        return new BaselineProfile(final.Tests, roster, coverage, baseline?.SuiteMs ?? final.Tests.Sum(test => test.BaselineMs));
    }
}
