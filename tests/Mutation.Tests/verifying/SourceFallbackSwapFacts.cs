using System.Collections.Concurrent;
using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>単体ソースの候補を、配備済みのテスト出力の対象 assembly の差し替えで判定するか、増分 build へ回すかの検査</summary>
/// <remarks>
/// 検査器が書いた assembly の中身で、代役の worker の実行の結末が決まる。
/// "kill" は元の名簿のテストが失敗し、"added" は変異で増えたテストだけが失敗し、"survive" は全テストが成功し、"hang" は必ず期限を超え、"slow" は渡された予算が所要に足りれば失敗を観測し、元の bytes ("original") は対照の結末になる
/// </remarks>
public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>元の名簿の唯一のテストの識別子</summary>
    private const string TestId = "test-0";

    /// <summary>
    /// 変わる assembly を検査器が全て書いた編集は、build を使わずに差し替えで検出と生存を判定し、前の変異の assembly と pdb を次の変異に残さないこと。
    /// 変異で増えたテストによる検出は、元の名簿に無いそのテストの表示名を添えること
    /// </summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_edit_with_every_changed_assembly_written_is_judged_by_swapping_without_a_build()
    {
        using var stage = new Stage(("kill", "kill-pdb"), ("survive", null), ("added", "added-pdb"));

        var result = await stage.CompleteAsync();

        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.Killed(TestId));
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(result.Verdicts[new MutantId(3)]).IsEqualTo(new MutantVerdict.Killed(Runs.AddedId) { KillerName = Runs.AddedName });
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(0);
        await Assert.That(stage.Builds.Built).IsEqualTo(0);
        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original, ("kill", "kill-pdb"), ("survive", "original-pdb"), ("added", "added-pdb")]);
        await Assert.That(stage.Progress).IsEquivalentTo(new RunProgress[]
        {
            new RunProgress.SourceProbed(1, 3), new RunProgress.SourceProbed(2, 3), new RunProgress.SourceProbed(3, 3),
            new RunProgress.SourceSwapped(1, 3), new RunProgress.SourceSwapped(2, 3), new RunProgress.SourceSwapped(3, 3),
        });
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.dll"))).IsEqualTo("original");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.pdb"))).IsEqualTo("original-pdb");
        await Assert.That(stage.Beside).IsEmpty();
    }

    /// <summary>作り直した利用側を含む全ての assembly を配備された全ての場所で差し替え、テストが書いた file を次の変異に残さないこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task Every_mutant_runs_against_the_deployed_output_with_only_its_own_assemblies_replaced()
    {
        using var stage = new Stage(("survive", null), ("kill", null)) { Consumer = "rebuilt" };
        stage.Runs.Litters = true;

        var result = await stage.CompleteAsync();

        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.Killed(TestId));
        await Assert.That(stage.Runs.Lanes.Count).IsEqualTo(3);
        foreach (var assembly in new[] { "survive", "kill" })
        {
            await Assert.That(stage.Runs.Lanes).Contains(string.Join(
                '\n', "Consumer.dll=rebuilt", "Target.dll=" + assembly, "Target.pdb=original-pdb", "Tests.dll=tests", "data/input.txt=input",
                "plugins/Consumer.dll=rebuilt"));
        }
    }

    /// <summary>変わる assembly の全ては書けなかった編集は、差し替えずに候補群の増分 build へ回すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_edit_without_every_changed_assembly_goes_to_the_incremental_build()
    {
        using var stage = new Stage(("kill", null));
        stage.Builds.Incomplete = "csc の後の task Exec (StampAssembly) が対象の中間 assembly を受け取る";

        var result = await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEmpty();
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        await Assert.That(stage.Progress).IsEquivalentTo(new RunProgress[] { new RunProgress.SourceProbed(1, 1), new RunProgress.SourceRebuilt(1, 1) });
        await Assert.That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure($"{Workspaces.Stage}: {Workspaces.Detail}")));
    }

    /// <summary>元の bytes のままの写しで元の全テストが成功しなければ、写しの場所のせいで失敗するテストを検出と数えず、理由を添えて増分 build へ回すこと</summary>
    /// <param name="control">元の bytes のままの写しでの実行の結末</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments(nameof(NativeTestCompletion.TimedOut))]
    [Arguments(nameof(NativeTestCompletion.TestsFailed))]
    [Arguments(nameof(NativeTestCompletion.Abnormal))]
    [Arguments(Runs.OtherRoster)]
    public async Task A_copy_whose_original_tests_do_not_pass_judges_nothing(string control)
    {
        using var stage = new Stage(("kill", null), ("survive", null));
        stage.Runs.Displaced = control;

        await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original]);
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        var routed = stage.Routed!;
        await Assert.That((routed.Swapped, routed.Rebuilt.Sum(reason => reason.Count))).IsEqualTo((0, 2));
        await Assert.That(stage.Beside).IsEmpty();
    }

    /// <summary>元の全テストが成功しない写しが一つでもあれば、その写しで走る変異だけを検出と数えないよう、差し替えで判定しないこと</summary>
    /// <param name="lane">元の全テストが失敗する写しの名前の末尾</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments("-0")]
    [Arguments("-1")]
    public async Task One_copy_whose_original_tests_fail_judges_nothing(string lane)
    {
        using var stage = new Stage(("kill", null), ("survive", null)) { Lanes = 2 };
        stage.Runs.Displaced = nameof(NativeTestCompletion.TestsFailed);
        stage.Runs.DisplacedLane = lane;

        await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original, Runs.Original]);
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        await Assert.That(stage.Routed!.Swapped).IsEqualTo(0);
        await Assert.That(stage.Beside).IsEmpty();
    }

    /// <summary>期限を超えた変異は、元の bytes に戻した同じ lane の対照の所要時間から予算を作り直して再実行し、また超えたときだけ期限切れとすること</summary>
    /// <param name="assembly">検査器が書く変異の assembly の中身</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments("hang")]
    [Arguments("slow")]
    public async Task A_timed_out_swap_is_re_run_under_the_budget_the_original_bytes_measured(string assembly)
    {
        using var stage = new Stage((assembly, null));
        stage.Runs.ControlMs = Runs.SlowMs;

        var result = await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original, (assembly, "original-pdb"), Runs.Original, (assembly, "original-pdb")]);
        await Assert.That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(assembly == "hang" ? new MutantVerdict.TimedOut() : new MutantVerdict.Killed(TestId));
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.dll"))).IsEqualTo("original");
    }

    /// <summary>期限を超えた変異の対照が今の機での所要時間を与えなければ、再実行せず、対照の結末に応じた未判定にすること</summary>
    /// <param name="control">対照の結末</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments(nameof(NativeTestCompletion.TimedOut))]
    [Arguments(nameof(NativeTestCompletion.Cancelled))]
    [Arguments(nameof(NativeTestCompletion.TestsFailed))]
    [Arguments(nameof(NativeTestCompletion.Abnormal))]
    [Arguments(Runs.OtherRoster)]
    public async Task A_timed_out_swap_without_a_passing_control_is_unjudged(string control)
    {
        using var stage = new Stage(("hang", null));
        stage.Runs.Control = control;

        var result = await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original, ("hang", "original-pdb"), Runs.Original]);
        var cause = result.Verdicts[new MutantId(1)] is MutantVerdict.Unjudged unjudged ? unjudged.Cause : null;
        await Assert.That(cause).IsNotNull();
        await Assert.That(cause!.GetType().Name).IsEqualTo(control switch
        {
            nameof(NativeTestCompletion.TimedOut) => nameof(UnjudgedCause.ContendedTimeout),
            nameof(NativeTestCompletion.Cancelled) => nameof(UnjudgedCause.Interrupted),
            _ => nameof(UnjudgedCause.RunnerFailure),
        });
    }

    /// <summary>配備済みのテスト出力と、検査器が書く変異の assembly を置いた一時の対象</summary>
    private sealed class Stage : IDisposable
    {
        /// <summary>元の一括実行の所要</summary>
        public const double BatchMs = 10;

        private readonly string root = Directory.CreateTempSubdirectory("swap-facts-").FullName;
        private readonly Mutant[] mutants;

        /// <summary>変異ごとに検査器が書く assembly と pdb の中身を決めた対象</summary>
        /// <param name="emitted">連番 1 からの変異ごとの、assembly の中身と pdb の中身。pdb を書かなければ不在</param>
        public Stage(params (string Assembly, string? Symbols)[] emitted)
        {
            Directory.CreateDirectory(Deployed);
            File.WriteAllText(Path.Combine(Deployed, "Tests.dll"), "tests");
            File.WriteAllText(Path.Combine(Deployed, "Target.dll"), "original");
            File.WriteAllText(Path.Combine(Deployed, "Target.pdb"), "original-pdb");
            Directory.CreateDirectory(Path.Combine(Deployed, "plugins"));
            File.WriteAllText(Path.Combine(Deployed, "Consumer.dll"), "consumer");
            File.WriteAllText(Path.Combine(Deployed, "plugins", "Consumer.dll"), "consumer");
            Directory.CreateDirectory(Path.Combine(Deployed, "data"));
            File.WriteAllText(Path.Combine(Deployed, "data", "input.txt"), "input");
            mutants = emitted.Select((_, i) => new Mutant(new MutantId(i + 1), "BinaryOperatorMutator", Path.Combine(root, "Rules.cs"),
                new SourceSpan(1, 1, 1, 6), "a + b", "a - b", false)
            {
                ReferenceKey = $"key-{i + 1}", SourceEdit = new SourcePatch(0, 5, "a - b"), SourceDocumentSha256 = "00",
            }).ToArray();
            Builds = new ProbingBuilds(this, emitted);
        }

        /// <summary>配備済みのテスト出力</summary>
        public string Deployed => Path.Combine(root, "deployed");

        /// <summary>配備済みのテスト出力の隣に残ったもの</summary>
        public IEnumerable<string> Beside => Directory.EnumerateFileSystemEntries(root, "deployed.mutation-*");

        /// <summary>検査器が作り直した利用側の assembly の中身。利用側が変わらなければ不在</summary>
        public string? Consumer { get; init; }

        /// <summary>strict の同時検査数</summary>
        public int Lanes { get; init; } = 1;

        /// <summary>build と検査器の代役</summary>
        public ProbingBuilds Builds { get; }

        /// <summary>作業領域の代役</summary>
        public Workspaces Workspaces { get; } = new();

        /// <summary>差し替えたテスト出力を実行する worker の代役</summary>
        public Runs Runs { get; } = new();

        /// <summary>単体検査の段の進行の出来事。振り分けの一行は除く</summary>
        public ConcurrentQueue<RunProgress> Progress { get; } = new();

        /// <summary>単体検査の候補の振り分け</summary>
        public RunProgress.SourceRouted? Routed { get; private set; }

        /// <summary>全変異を単体ソースの候補とした対象の単体検査</summary>
        public Task<TargetResult> CompleteAsync()
        {
            var tests = new[] { new TestCaseInfo(new TestIndex(0), "Calc.Add", BatchMs, true, TestId) };
            var baseline = new BaselineProfile(tests, new TestRoster([TestId], [(long)BatchMs]),
                new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId>(), null), BatchMs);
            var execution = new ExecutionSettings(1, false, false, false) { StrictConcurrency = Lanes };
            var projects = new TargetProjects(Path.Combine(root, "Target.csproj"), Path.Combine(root, "Tests.csproj"), "Debug");
            var request = new RunRequest([projects], new MutationSelection([], null, false, [], []), execution, Path.Combine(root, "out"), false);
            var session = new PipelineSession(request, new RunLayout(Path.Combine(root, "out"), request.Selection), new WorkerHost("dotnet", "worker.dll"),
                progress =>
                {
                    if (progress is RunProgress.SourceRouted routed)
                    {
                        Routed = routed;
                    }
                    else
                    {
                        Progress.Enqueue(progress);
                    }
                }, new PhaseClock(), CancellationToken.None);
            var target = new Target(projects, Path.Combine(Deployed, "Tests.dll"))
            {
                Subject = new CscInvocation(projects.ProjectPath, [], "obj/Target.dll"), SubjectBinlog = Path.Combine(root, "build.binlog"),
            };
            var fast = new TargetResult("Target", [], new Dictionary<MutantId, MutantVerdict>(), tests, TargetTimings.None, [], 0,
                new Dictionary<MutantId, DetectionRow>());
            var artifact = new MutatedArtifact([], new HashSet<MutantId>(), null, 0, 0) { SourceOnly = mutants };
            var engine = new ReplayReference(Workspaces, Builds, new Unused(), new Unused(), new Reports());
            return SourceFallback.CompleteAsync(engine, Runs, session, target, fast, artifact, baseline);
        }

        public void Dispose() => Directory.Delete(root, recursive: true);
    }

    /// <summary>生成を使わない準備済みの対象</summary>
    private sealed record Target(TargetProjects Request, string TestAssemblyPath) : PreparedTarget(Request, TestAssemblyPath, "Target", null, null)
    {
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(string mutatedDirectory, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }
}
