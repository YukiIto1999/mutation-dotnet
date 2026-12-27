using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>候補群の作業領域を開かせず、開こうとした回数を記録する代役</summary>
    private sealed class Workspaces : IReferenceWorkspaces
    {
        public const string Stage = "input";
        public const string Detail = "代役は作業領域を作らない";

        /// <summary>作業領域を求められた回数</summary>
        public int Prepared { get; private set; }

        public Result<ReferenceLayout, ReferenceFailure> Prepare(
            IReadOnlyList<string> roots,
            string? scratch,
            IReadOnlyList<string> projects,
            IgnoredOmissions omissions,
            string output
        )
        {
            Prepared++;
            return Result.Failed(new ReferenceFailure(Stage, Detail));
        }

        public Result<ReferenceLayout, ReferenceFailure> Materialize(ReferenceLayout layout) =>
            throw new NotSupportedException();

        public ReferenceFailure? CheckIgnoredInputs(ReferenceLayout layout, string binlog) =>
            throw new NotSupportedException();

        public Result<ReferenceLayout, ReferenceFailure> Apply(
            ReferenceLayout layout,
            ReferenceMutant mutant
        ) => throw new NotSupportedException();

        public ReferenceFailure? Restore(ReferenceLayout layout, string document) =>
            throw new NotSupportedException();

        public WorkspaceMark Mark(ReferenceLayout layout) => throw new NotSupportedException();

        public ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark) =>
            throw new NotSupportedException();

        public void Remove(ReferenceLayout layout) => throw new NotSupportedException();
    }

    /// <summary>lane の対象 assembly の中身で結末を決め、実行ごとに lane の assembly と pdb の中身を記録する worker の代役</summary>
    private sealed class Runs : IWorkerRuns
    {
        /// <summary>"slow" の変異の所要。元の実行から決めた予算には収まらない</summary>
        public const double SlowMs = 100_000;

        /// <summary>元の bytes の対照が成功したときの所要</summary>
        public double ControlMs { get; set; } = Stage.BatchMs;

        /// <summary>"tight" の変異が使う常駐メモリ。元の実行から決めた上限には収まらない</summary>
        public const long TightBytes = 4L << 30;

        /// <summary>元の bytes の対照の常駐メモリの最大。測れなければ不在</summary>
        public long? ControlPeakBytes { get; set; }

        /// <summary>実行ごとの、起動情報が課した常駐メモリの上限。課さなければ不在</summary>
        public List<long?> MemoryLimits { get; } = [];

        /// <summary>元の bytes の対照が、元の名簿と違うテストだけを走らせて成功したことにする結末の名前</summary>
        public const string OtherRoster = nameof(OtherRoster);

        /// <summary>"added" の変異が増やすテストの識別子</summary>
        public const string AddedId = "test-added";

        /// <summary>"added" の変異が増やすテストの表示名</summary>
        public const string AddedName = "Calc.Add(row: 3)";

        /// <summary>元の bytes の実行で見える対象 assembly と pdb の中身</summary>
        public static readonly (string Assembly, string Symbols) Original = (
            "original",
            "original-pdb"
        );

        /// <summary>期限切れの後に測る、元の bytes の対照の結末</summary>
        public string Control { get; set; } = nameof(NativeTestCompletion.Passed);

        /// <summary>差し替えの前に写しを確かめる、写しごとの元の bytes の最初の実行の結末</summary>
        public string Displaced { get; set; } = nameof(NativeTestCompletion.Passed);

        /// <summary>最初の実行が Displaced の結末になる写しの名前の末尾。空なら全ての写し</summary>
        public string DisplacedLane { get; set; } = "";

        /// <summary>実行ごとの lane の対象 assembly と pdb の中身。pdb が無ければ空</summary>
        public List<(string Assembly, string Symbols)> Seen { get; } = [];

        /// <summary>実行ごとの、始まる前の lane の全 file の相対 path と中身</summary>
        public List<string> Lanes { get; } = [];

        /// <summary>テストが自分の出力 directory の file を足し、書き換え、消したことにするか</summary>
        public bool Litters { get; set; }

        /// <summary>実行ごとの、起動情報が strict を指定したか</summary>
        public List<bool> Strict { get; } = [];

        /// <summary>実行を記録した後に呼ぶ処理</summary>
        public Action OnRun { get; set; } = () => { };

        private readonly HashSet<string> visited = new(StringComparer.Ordinal);

        public WorkerHost Host { get; } = new("dotnet", "worker.dll");

        public Task<NativeTestRun> RunSuiteAsync(
            WorkerLaunchPlan launch,
            double budgetMs,
            CancellationToken cancellation
        )
        {
            var lane = Path.GetDirectoryName(launch.TestAssemblyPath)!;
            var assembly = File.ReadAllText(Path.Combine(lane, "Target.dll"));
            var pdb = Path.Combine(lane, "Target.pdb");
            var files = Directory
                .GetFiles(lane, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(file =>
                    $"{Path.GetRelativePath(lane, file).Replace('\\', '/')}={File.ReadAllText(file)}"
                );
            string control;
            lock (Seen)
            {
                control = visited.Add(lane) ? First(lane) : Control;
                Seen.Add((assembly, File.Exists(pdb) ? File.ReadAllText(pdb) : ""));
                Lanes.Add(string.Join('\n', files));
                Strict.Add(launch.Strict);
                MemoryLimits.Add(launch.MemoryLimitBytes);
            }

            OnRun();

            if (Litters)
            {
                File.AppendAllText(Path.Combine(lane, "Tests.dll"), "-changed");
                Directory.Delete(Path.Combine(lane, "data"), recursive: true);
                Directory.CreateDirectory(Path.Combine(lane, "cache", "deep"));
                File.WriteAllText(Path.Combine(lane, "cache", "deep", "entry.bin"), "cached");
                File.WriteAllText(Path.Combine(lane, "run.log"), "ran");
            }

            static NativeTestRun Ran(
                NativeTestCompletion completion,
                NativeTestOutcome outcome,
                double elapsed
            ) =>
                new(
                    completion,
                    [new NativeTestResult(TestId, "Calc.Add", outcome, outcome.ToString())],
                    null,
                    [],
                    null,
                    "",
                    elapsed
                );
            static NativeTestRun Unfinished(NativeTestCompletion completion, double elapsed) =>
                new(completion, [], null, [], null, "", elapsed);
            var timedOut = Unfinished(new NativeTestCompletion.TimedOut(budgetMs / 1000), budgetMs);
            var bloated = Unfinished(
                new NativeTestCompletion.MemoryExceeded(launch.MemoryLimitBytes ?? 0),
                Stage.BatchMs
            );
            return Task.FromResult(
                (assembly, control) switch
                {
                    ("kill", _) => Ran(
                        new NativeTestCompletion.TestsFailed(1),
                        NativeTestOutcome.Failed,
                        Stage.BatchMs
                    ),
                    ("added", _) => new NativeTestRun(
                        new NativeTestCompletion.TestsFailed(1),
                        [
                            new NativeTestResult(
                                TestId,
                                "Calc.Add",
                                NativeTestOutcome.Passed,
                                "Passed"
                            ),
                            new NativeTestResult(
                                AddedId,
                                AddedName,
                                NativeTestOutcome.Failed,
                                "Failed"
                            ),
                        ],
                        null,
                        [],
                        null,
                        "",
                        Stage.BatchMs
                    ),
                    ("vanish", _) => Ran(
                        new NativeTestCompletion.Passed(),
                        NativeTestOutcome.Passed,
                        Stage.BatchMs
                    ) with
                    {
                        Results =
                        [
                            new NativeTestResult(
                                AddedId,
                                AddedName,
                                NativeTestOutcome.Passed,
                                "Passed"
                            ),
                        ],
                    },
                    ("cancel", _) => Unfinished(
                        new NativeTestCompletion.Cancelled(),
                        Stage.BatchMs
                    ),
                    ("survive", _) => Ran(
                        new NativeTestCompletion.Passed(),
                        NativeTestOutcome.Passed,
                        Stage.BatchMs
                    ),
                    ("slow", _) when budgetMs >= SlowMs => Ran(
                        new NativeTestCompletion.TestsFailed(1),
                        NativeTestOutcome.Failed,
                        SlowMs
                    ),
                    ("tight", _) when launch.MemoryLimitBytes >= TightBytes => Ran(
                        new NativeTestCompletion.TestsFailed(1),
                        NativeTestOutcome.Failed,
                        Stage.BatchMs
                    ),
                    ("bloat" or "tight", _) => bloated,
                    ("hang" or "slow", _) or (_, nameof(NativeTestCompletion.TimedOut)) => timedOut,
                    (_, nameof(NativeTestCompletion.Cancelled)) => Unfinished(
                        new NativeTestCompletion.Cancelled(),
                        Stage.BatchMs
                    ),
                    (_, nameof(NativeTestCompletion.Abnormal)) => Unfinished(
                        new NativeTestCompletion.Abnormal("host が落ちた"),
                        Stage.BatchMs
                    ),
                    (_, nameof(NativeTestCompletion.TestsFailed)) => Ran(
                        new NativeTestCompletion.TestsFailed(1),
                        NativeTestOutcome.Failed,
                        Stage.BatchMs
                    ),
                    (_, OtherRoster) => Ran(
                        new NativeTestCompletion.Passed(),
                        NativeTestOutcome.Passed,
                        Stage.BatchMs
                    ) with
                    {
                        Results =
                        [
                            new NativeTestResult(
                                "other",
                                "Calc.Other",
                                NativeTestOutcome.Passed,
                                "Passed"
                            ),
                        ],
                    },
                    _ => Ran(
                        new NativeTestCompletion.Passed(),
                        NativeTestOutcome.Passed,
                        ControlMs
                    ) with
                    {
                        PeakBytes = ControlPeakBytes,
                    },
                }
            );
        }

        private string First(string lane) =>
            lane.EndsWith(DisplacedLane, StringComparison.Ordinal)
                ? Displaced
                : nameof(NativeTestCompletion.Passed);

        public Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(
            WorkerLaunchPlan launch,
            CancellationToken cancellation
        ) => throw new NotSupportedException();

        public Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
            WorkerLaunchPlan launch,
            int concurrency,
            VerificationMode mode,
            bool walk,
            CancellationToken cancellation
        ) => throw new NotSupportedException();

        public Task<OrchestrationResult> ExecuteAsync(
            WorkerLaunchPlan launch,
            BaselineProfile baseline,
            IReadOnlyList<MutantPlan> plans,
            int concurrency,
            bool detectionMatrix,
            Action<RunProgress> progress,
            ExecutionControl control
        ) => throw new NotSupportedException();
    }

    /// <summary>差し替えの記録を書いた path だけを返す代役</summary>
    private sealed class Reports : IReferenceReports
    {
        public string WriteCandidates(string outputDirectory, ReferenceCatalog catalog) =>
            throw new NotSupportedException();

        public string WriteResult(string outputDirectory, ReferenceResult result) =>
            throw new NotSupportedException();

        public string WriteProbe(string outputDirectory, Mutant mutant, string detail) =>
            Path.Combine(outputDirectory, "probe.json");

        public string WriteSwap(
            string outputDirectory,
            Mutant mutant,
            IReadOnlyList<CompiledAssembly> assemblies,
            NativeTestRun run,
            ReferenceVerdict verdict
        ) => Path.Combine(outputDirectory, "result.json");
    }

    /// <summary>この経路が呼ばない port の代役</summary>
    private sealed class Unused : IReferenceMutants, INativeTestRuns
    {
        public IReadOnlyList<ReferenceMutant> Enumerate(
            CscInvocation sut,
            IReadOnlySet<string> documents,
            IReadOnlyList<string>? operators = null
        ) => throw new NotSupportedException();

        public Task<NativeTestRun> RunAsync(
            NativeTestLaunch launch,
            IReadOnlyList<string> uids,
            string resultsDirectory,
            string? publishedDirectory,
            RunLimits limits,
            CancellationToken cancellation
        ) => throw new NotSupportedException();

        public Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(
            NativeTestLaunch launch,
            IReadOnlyList<string> uids
        ) => throw new NotSupportedException();

        public Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(
            NativeTestLaunch launch,
            IReadOnlyList<string> uids
        ) => throw new NotSupportedException();
    }
}
