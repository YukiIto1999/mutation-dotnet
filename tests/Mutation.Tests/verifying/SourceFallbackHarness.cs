using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>配備済みのテストを差し替えない単体検査を基準経路の代役 <see cref="ReferenceScene"/> の上で走らせる足場</summary>
internal static class SourceFallbackHarness
{
    /// <summary>全件が成功した worker の名簿</summary>
    /// <param name="count">テストの件数</param>
    /// <returns>UID が uid-0 から並ぶ名簿</returns>
    public static TestCaseInfo[] Roster(int count) =>
        [
            .. Enumerable
                .Range(0, count)
                .Select(i => new TestCaseInfo(new TestIndex(i), $"Calc.Test{i}", 1, $"uid-{i}")),
        ];

    /// <summary>対象の文書に鍵を持つ単体ソースの変異</summary>
    /// <param name="id">変異の連番</param>
    /// <param name="key">鍵(単体の編集で表せなければ不在)</param>
    /// <param name="document">Target の下の file 名</param>
    /// <returns>source の編集を持つ変異</returns>
    public static Mutant Member(int id, string? key, string document = "Rules.cs") =>
        new(
            new MutantId(id),
            "BinaryOperatorMutator",
            new ReferenceScene().Document(document),
            new SourceSpan(1, 1, 1, 6),
            "a + b",
            "a - b",
            false
        )
        {
            ReferenceKey = key,
            SourceEdit = new SourcePatch(0, 5, "a - b"),
            SourceDocumentSha256 = "00",
        };

    /// <summary>worker 一件の名簿を使う取り消しの無い単体検査</summary>
    /// <param name="scene">基準経路の代役</param>
    /// <param name="mutants">単体ソースの候補</param>
    /// <returns>単体検査を合流した対象結果</returns>
    public static Task<TargetResult> JudgeAll(ReferenceScene scene, params Mutant[] mutants) =>
        JudgeAsync(scene, false, Roster(1), CancellationToken.None, mutants);

    /// <summary>
    /// 全変異を単体ソースの候補とした単体検査
    /// scene が compile の記録を持つ場合は候補を検査器にかける方式
    /// </summary>
    /// <param name="scene">基準経路の代役</param>
    /// <param name="matrix">検出行列を求める走行か</param>
    /// <param name="observed">worker が観測した元の名簿</param>
    /// <param name="cancellation">走行の取り消し</param>
    /// <param name="mutants">単体ソースの候補</param>
    /// <returns>単体検査を合流した対象結果</returns>
    public static Task<TargetResult> JudgeAsync(
        ReferenceScene scene,
        bool matrix,
        TestCaseInfo[] observed,
        CancellationToken cancellation,
        params Mutant[] mutants
    ) =>
        JudgeAsync(
            scene,
            matrix,
            observed,
            new MutatedArtifact([], new HashSet<MutantId>(), null, 0, 0) { SourceOnly = mutants },
            cancellation
        );

    /// <summary>生成の成果が単体ソースの候補とする変異の単体検査</summary>
    /// <param name="scene">基準経路の代役</param>
    /// <param name="matrix">検出行列を求める走行か</param>
    /// <param name="observed">worker が観測した元の名簿</param>
    /// <param name="artifact">rollback した変異と織り込めない変異を持つ生成の成果</param>
    /// <param name="cancellation">走行の取り消し</param>
    /// <returns>単体検査を合流した対象結果</returns>
    public static Task<TargetResult> JudgeAsync(
        ReferenceScene scene,
        bool matrix,
        TestCaseInfo[] observed,
        MutatedArtifact artifact,
        CancellationToken cancellation
    ) =>
        JudgeAsync(
            scene,
            new ExecutionSettings(1, false, false, matrix),
            observed,
            artifact,
            cancellation
        );

    /// <summary>生成の成果が単体ソースの候補とする変異について実行と判定の制御を指定した単体検査</summary>
    /// <param name="scene">基準経路の代役</param>
    /// <param name="execution">走行の実行と判定の制御</param>
    /// <param name="observed">worker が観測した元の名簿</param>
    /// <param name="artifact">rollback した変異と織り込めない変異を持つ生成の成果</param>
    /// <param name="cancellation">走行の取り消し</param>
    /// <param name="earlier">先の回の判定を持つ対象結果(最初の回なら不在)</param>
    /// <returns>単体検査を合流した対象結果</returns>
    public static Task<TargetResult> JudgeAsync(
        ReferenceScene scene,
        ExecutionSettings execution,
        TestCaseInfo[] observed,
        MutatedArtifact artifact,
        CancellationToken cancellation,
        TargetResult? earlier = null
    )
    {
        var projects = scene.Projects;
        var output = Path.Combine(scene.Root, "out");
        var request = new RunRequest(
            [projects],
            new MutationSelection([], null, false, [], []),
            execution,
            output,
            false
        );
        var session = new PipelineSession(
            request,
            new RunLayout(output, request.Selection),
            new WorkerHost("dotnet", "worker.dll"),
            _ => { },
            cancellation
        );
        var state =
            earlier
            ?? new TargetResult(
                "Target",
                [.. artifact.Mutants, .. artifact.SourceOnly],
                new Dictionary<MutantId, MutantVerdict>(),
                observed,
                TargetTimings.None,
                [],
                0,
                new Dictionary<MutantId, DetectionRow>()
            );
        Mutant[] candidates =
        [
            .. artifact.Mutants.Where(mutant => artifact.CompileErrorIds.Contains(mutant.Id)),
            .. artifact.SourceOnly,
        ];
        var baseline = new BaselineProfile(
            observed,
            new TestRoster([.. observed.Select(test => test.Id!)], [.. observed.Select(_ => 0L)]),
            new CoverageMap(
                new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
                new HashSet<MutantId>(),
                null
            ),
            1
        );
        var target = new Target(projects, Path.Combine(scene.Root, "deployed", "Tests.dll"))
        {
            Subject = scene.Subject,
            SubjectBinlog = Path.Combine(scene.Root, "build.binlog"),
        };
        return SourceFallback.CompleteAsync(
            new ReplayReference(scene, scene, scene, scene, scene),
            new FakePipeline(),
            session,
            target,
            state,
            candidates,
            baseline,
            (_, _) => { }
        );
    }

    /// <summary>単体検査の結果に含まれる判定を連番順にまとめた要約</summary>
    /// <param name="result">単体検査を合流した対象結果</param>
    /// <returns>判定の種類と検出したテスト・診断・未判定の理由</returns>
    public static IEnumerable<string> Verdicts(TargetResult result) =>
        result
            .Verdicts.OrderBy(pair => pair.Key.Value)
            .Select(pair =>
                pair.Value switch
                {
                    MutantVerdict.Killed killed => $"Killed:{killed.KillerTest}",
                    MutantVerdict.Survived => "Survived",
                    MutantVerdict.CompileError rejected => $"CompileError:{rejected.Detail}",
                    MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure } =>
                        $"Unjudged:{failure.Detail}",
                    MutantVerdict.Unjudged unjudged => $"Unjudged:{unjudged.Cause.GetType().Name}",
                    var other => other.ToString(),
                }
            );

    /// <summary>生成を使わない準備済みの対象</summary>
    /// <param name="Request">元の対象とテストの project</param>
    /// <param name="TestAssemblyPath">配備済みのテスト assembly</param>
    private sealed record Target(TargetProjects Request, string TestAssemblyPath)
        : PreparedTarget(Request, TestAssemblyPath, "Target", UnverifiedInputs.Identity, null)
    {
        /// <inheritdoc/>
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        ) => throw new NotSupportedException();
    }
}
