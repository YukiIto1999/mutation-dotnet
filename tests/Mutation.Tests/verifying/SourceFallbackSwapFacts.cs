using System.Collections.Concurrent;
using System.Globalization;
using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>単体ソースの候補を、配備済みのテスト出力の対象 assembly の差し替えで判定するか、増分 build へ回すかの検査</summary>
/// <remarks>
/// 検査器が書いた assembly の中身で、代役の worker の実行の結末が決まる。
/// "kill" は元の名簿のテストが失敗し、"survive" は全テストが成功し、"hang" は必ず期限を超え、"slow" は渡された予算が所要に足りれば失敗を観測し、元の bytes ("original") は対照の結末になる
/// </remarks>
public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>元の名簿の唯一のテストの識別子</summary>
    private const string TestId = "test-0";

    /// <summary>変わる assembly を検査器が全て書いた編集は、build を使わずに差し替えで検出と生存を判定し、前の変異の assembly と pdb を次の変異に残さないこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_edit_with_every_changed_assembly_written_is_judged_by_swapping_without_a_build()
    {
        using var stage = new Stage(("kill", "kill-pdb"), ("survive", null));

        var result = await stage.CompleteAsync();

        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.Killed(TestId));
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(0);
        await Assert.That(stage.Builds.Built).IsEqualTo(0);
        await Assert.That(stage.Runs.Seen).IsEquivalentTo([("kill", "kill-pdb"), ("survive", (string?)null)]);
        await Assert.That(stage.Progress).IsEquivalentTo(new RunProgress[]
        {
            new RunProgress.SourceProbed(1, 2), new RunProgress.SourceProbed(2, 2), new RunProgress.SourceSwapped(1, 2), new RunProgress.SourceSwapped(2, 2),
        });
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.dll"))).IsEqualTo("original");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.pdb"))).IsEqualTo("original-pdb");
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
        await Assert.That(stage.Runs.Lanes.Count).IsEqualTo(2);
        foreach (var assembly in new[] { "survive", "kill" })
        {
            await Assert.That(stage.Runs.Lanes).Contains(string.Join(
                '\n', "Consumer.dll=rebuilt", "Target.dll=" + assembly, "Tests.dll=tests", "data/input.txt=input", "plugins/Consumer.dll=rebuilt"));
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

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([(assembly, (string?)null), ("original", "original-pdb"), (assembly, null)]);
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

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([("hang", (string?)null), ("original", "original-pdb")]);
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

        /// <summary>検査器が作り直した利用側の assembly の中身。利用側が変わらなければ不在</summary>
        public string? Consumer { get; init; }

        /// <summary>build と検査器の代役</summary>
        public ProbingBuilds Builds { get; }

        /// <summary>作業領域の代役</summary>
        public Workspaces Workspaces { get; } = new();

        /// <summary>差し替えたテスト出力を実行する worker の代役</summary>
        public Runs Runs { get; } = new();

        /// <summary>単体検査の段の進行の出来事。振り分けの一行は除く</summary>
        public ConcurrentQueue<RunProgress> Progress { get; } = new();

        /// <summary>全変異を単体ソースの候補とした対象の単体検査</summary>
        public Task<TargetResult> CompleteAsync()
        {
            var tests = new[] { new TestCaseInfo(new TestIndex(0), "Calc.Add", BatchMs, true, TestId) };
            var baseline = new BaselineProfile(tests, new TestRoster([TestId], [(long)BatchMs]),
                new CoverageMap(new Dictionary<MutantId, IReadOnlyList<TestIndex>>(), new HashSet<MutantId>(), null), BatchMs);
            var execution = new ExecutionSettings(1, false, false, false);
            var projects = new TargetProjects(Path.Combine(root, "Target.csproj"), Path.Combine(root, "Tests.csproj"), "Debug");
            var request = new RunRequest([projects], new MutationSelection([], null, false, [], []), execution, Path.Combine(root, "out"), false);
            var session = new PipelineSession(request, new RunLayout(Path.Combine(root, "out"), request.Selection), new WorkerHost("dotnet", "worker.dll"),
                progress =>
                {
                    if (progress is not RunProgress.SourceRouted)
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

    /// <summary>build を記録し、検査器として決めた中身の assembly を書く代役</summary>
    private sealed class ProbingBuilds(Stage stage, (string Assembly, string? Symbols)[] emitted) : IReferenceBuilds
    {
        /// <summary>変わる assembly の全ては書けなかったことにする理由。書けたことにするなら不在</summary>
        public string? Incomplete { get; set; }

        /// <summary>build を求められた回数</summary>
        public int Built { get; private set; }

        public Task<ReferenceFailure?> RebuildAsync(TargetProjects projects, string evidenceDirectory, string control, TimeSpan timeout, CancellationToken cancellation)
        {
            Built++;
            return Task.FromResult<ReferenceFailure?>(new ReferenceFailure("build", "代役"));
        }

        public Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
            TargetProjects projects, string evidenceDirectory, string? control, TimeSpan timeout, CancellationToken cancellation)
        {
            Built++;
            return Task.FromResult<Result<ReferenceBuild, ReferenceFailure>>(Result.Failed(new ReferenceFailure("build", "代役")));
        }

        public Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
            ProbeSubject subject, IReadOnlyList<Mutant> mutants, string emitDirectory, Action probed, TimeSpan timeout, CancellationToken cancellation)
        {
            var branches = mutants.Select(mutant =>
            {
                probed();
                if (Incomplete is not null)
                {
                    return new ProbeOutcome.Accepted(Incomplete);
                }

                var (assembly, symbols) = emitted[mutant.Id.Value - 1];
                var directory = Directory.CreateDirectory(Path.Combine(emitDirectory, mutant.Id.Value.ToString(CultureInfo.InvariantCulture))).FullName;
                var outputs = new List<CompiledAssembly> { Write(directory, "Target", assembly, symbols, "Target.dll") };
                if (stage.Consumer is { } consumer)
                {
                    outputs.Add(Write(directory, "Consumer", consumer, null, "Consumer.dll", Path.Combine("plugins", "Consumer.dll")));
                }

                return (ProbeOutcome)new ProbeOutcome.Emitted(outputs);
            }).ToArray();
            return Task.FromResult<IReadOnlyList<ProbeOutcome>>(branches);
        }

        /// <summary>assembly 一つと、あれば pdb の書き出し</summary>
        private CompiledAssembly Write(string directory, string name, string assembly, string? symbols, params string[] deployed)
        {
            var path = Path.Combine(directory, name + ".dll");
            File.WriteAllText(path, assembly);
            var pdb = symbols is null ? null : Path.ChangeExtension(path, ".pdb");
            if (pdb is not null)
            {
                File.WriteAllText(pdb, symbols);
            }

            return new CompiledAssembly(path, pdb, [.. deployed.Select(relative => Path.Combine(stage.Deployed, relative))]);
        }
    }

    /// <summary>生成を使わない準備済みの対象</summary>
    private sealed record Target(TargetProjects Request, string TestAssemblyPath) : PreparedTarget(Request, TestAssemblyPath, "Target", null, null)
    {
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(string mutatedDirectory, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }
}
