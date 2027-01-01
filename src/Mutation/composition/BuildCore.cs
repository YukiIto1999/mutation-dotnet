using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure;
using Mutation.Infrastructure.Git;
using Mutation.Infrastructure.Msbuild;
using Mutation.Infrastructure.Reports;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Snapshot;
using Mutation.Infrastructure.Workers;
using TypeModeling.Domain;

namespace Mutation.Composition;

/// <summary>変異検査の公開 application 入口と外部依存の組み立て</summary>
public static class BuildCore
{
    /// <summary>全 adapter の配線と公開 operation の組み立て</summary>
    /// <returns>外部へ公開する変異検査の operation</returns>
    public static MutationApi Create()
    {
        var workerRuns = new WorkerRuns();
        var snapshots = new Snapshots();
        var mutantSource = new MutationSource(
            new PrepareTarget(new BinlogBuilds(), new TargetLocations()),
            new GenerateMutants(new MutationCompilation(), new ChangedLinesFromGit()),
            new Fingerprints(),
            new ProjectEvaluations()
        );
        return new MutationApi(
            new RunMutationTesting(
                mutantSource,
                workerRuns,
                snapshots,
                new VerificationReports(),
                BuildReference.Create()
            ),
            new JudgeChangedLines(new RecordedReports(), new ChangedLinesFromGit())
        );
    }

    /// <summary>明示した演算子集合を実行できない理由</summary>
    /// <param name="names">CLI が受け取った演算子の名前の列</param>
    /// <returns>空集合や未登録の名前に対する診断</returns>
    public static string? OperatorSelectionError(IReadOnlyList<string>? names)
    {
        if (names is null)
        {
            return null;
        }

        var available = CandidateCollector.AvailableOperators.Select(op => op.Name).ToArray();
        var unknown = names.Except(available, StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Count > 0 && unknown.Length == 0)
        {
            return null;
        }

        var problem =
            unknown.Length == 0
                ? "--operators に演算子名がありません。"
                : $"--operators の {string.Join(", ", unknown)} は登録されていない演算子名です。";
        return $"{problem}指定できる演算子名: {string.Join(", ", available)}";
    }

    /// <summary>solution のテスト project とそれが直接参照する solution 内の非テスト project の組</summary>
    /// <param name="solution">`.sln` か `.slnx` の path</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="frameworks">
    /// 検査する target framework の指定
    /// 空ならテスト project が一つだけ持つ target framework
    /// </param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>対象の列か解決できない理由</returns>
    public static Task<Result<IReadOnlyList<TargetProjects>, PipelineFailure>> SolutionTargetsAsync(
        string solution,
        string configuration,
        IReadOnlyList<string> frameworks,
        CancellationToken cancellation
    ) => SolutionTargets.ResolveAsync(solution, configuration, frameworks, cancellation);

    /// <summary>
    /// 出力先の占有
    /// 二つの走行が同じ出力先を使うと互いの中間物と報告と判定の保存を破壊
    /// </summary>
    /// <param name="outputDirectory">走行の出力先の絶対 path(無ければ作成)</param>
    /// <returns>走行の間だけ持って破棄すると手放す占有か占有できない理由</returns>
    public static Result<IDisposable, PipelineFailure> OwnOutput(string outputDirectory) =>
        OutputOwnership.Acquire(outputDirectory);

    /// <summary>占有した出力先での明示的な走行の再開記録の作成と照合</summary>
    /// <param name="request">再開の指定を除いた実効引数</param>
    /// <param name="scoreThresholdBits">終了判定の閾値のビット列</param>
    /// <param name="resume">再開元の識別子(不在なら新しい走行)</param>
    /// <returns>走行の再開記録か開けなかった理由</returns>
    public static Result<IRunCheckpoint, PipelineFailure> OpenCheckpoint(
        RunRequest request,
        long scoreThresholdBits,
        string? resume
    ) => RunCheckpoint.Open(request, scoreThresholdBits, resume);
}
