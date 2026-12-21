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

        public Result<ReferenceLayout, ReferenceFailure> Prepare(IReadOnlyList<string> roots, string? scratch, IReadOnlyList<string> projects, IgnoredOmissions omissions)
        {
            Prepared++;
            return Result.Failed(new ReferenceFailure(Stage, Detail));
        }

        public Result<ReferenceLayout, ReferenceFailure> Materialize(ReferenceLayout layout) => throw new NotSupportedException();

        public ReferenceFailure? CheckIgnoredInputs(ReferenceLayout layout, string binlog, string output) => throw new NotSupportedException();

        public Result<ReferenceLayout, ReferenceFailure> Apply(ReferenceLayout layout, ReferenceMutant mutant) => throw new NotSupportedException();

        public ReferenceFailure? Restore(ReferenceLayout layout, string document) => throw new NotSupportedException();

        public WorkspaceMark Mark(ReferenceLayout layout) => throw new NotSupportedException();

        public ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark) => throw new NotSupportedException();

        public void Remove(ReferenceLayout layout) => throw new NotSupportedException();
    }

    /// <summary>lane の対象 assembly の中身で結末を決め、実行ごとに lane の assembly と pdb の中身を記録する worker の代役</summary>
    private sealed class Runs : IWorkerRuns
    {
        /// <summary>元の bytes の対照の所要を回ごとに並べた列。列を使い切った後は末尾の所要を返す</summary>
        public double[] ControlMs { get; set; } = [Stage.BatchMs];

        /// <summary>元の bytes の対照を実行した回数</summary>
        private int controls;

        /// <summary>実行ごとの lane の対象 assembly と pdb の中身。pdb が無ければ不在</summary>
        public List<(string Assembly, string? Symbols)> Seen { get; } = [];

        public WorkerHost Host { get; } = new("dotnet", "worker.dll");

        public Task<NativeTestRun> RunSuiteAsync(WorkerLaunchPlan launch, IReadOnlyList<string> ids, double budgetMs, CancellationToken cancellation)
        {
            var lane = Path.GetDirectoryName(launch.TestAssemblyPath)!;
            var assembly = File.ReadAllText(Path.Combine(lane, "Target.dll"));
            var pdb = Path.Combine(lane, "Target.pdb");
            lock (Seen)
            {
                Seen.Add((assembly, File.Exists(pdb) ? File.ReadAllText(pdb) : null));
            }

            static NativeTestRun Ran(NativeTestCompletion completion, NativeTestOutcome outcome, double elapsed) =>
                new(completion, [new NativeTestResult(TestId, "Calc.Add", outcome, outcome.ToString())], null, [], null, "", elapsed);
            return Task.FromResult(assembly switch
            {
                "kill" => Ran(new NativeTestCompletion.TestsFailed(1), NativeTestOutcome.Failed, Stage.BatchMs),
                "survive" => Ran(new NativeTestCompletion.Passed(), NativeTestOutcome.Passed, Stage.BatchMs),
                "hang" => new NativeTestRun(new NativeTestCompletion.TimedOut(budgetMs / 1000), [], null, [], null, "", budgetMs),
                _ => Ran(new NativeTestCompletion.Passed(), NativeTestOutcome.Passed, ControlMs[Math.Min(controls++, ControlMs.Length - 1)]),
            });
        }

        public Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(WorkerLaunchPlan launch, CancellationToken cancellation) =>
            throw new NotSupportedException();

        public Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
            WorkerLaunchPlan launch, int concurrency, VerificationMode mode, bool walk, CancellationToken cancellation) => throw new NotSupportedException();

        public Task<OrchestrationResult> ExecuteAsync(WorkerLaunchPlan launch, BaselineProfile baseline, IReadOnlyList<MutantPlan> plans, int concurrency,
            bool detectionMatrix, Action<RunProgress> progress, ExecutionControl control) => throw new NotSupportedException();
    }

    /// <summary>測り直す前の待ちを記録して、待たずに戻る時計の代役</summary>
    private sealed class Pauses : WorkerTiming
    {
        /// <summary>求められた待ちの列</summary>
        public List<TimeSpan> Waited { get; } = [];

        public override Task<bool> PauseAsync(TimeSpan delay, CancellationToken cancellation)
        {
            Waited.Add(delay);
            return Task.FromResult(true);
        }
    }

    /// <summary>差し替えの記録を書いた path だけを返す代役</summary>
    private sealed class Reports : IReferenceReports
    {
        public string WriteCandidates(string outputDirectory, ReferenceCatalog catalog) => throw new NotSupportedException();

        public string WriteResult(string outputDirectory, ReferenceResult result) => throw new NotSupportedException();

        public string WriteProbe(string outputDirectory, Mutant mutant, string detail) => throw new NotSupportedException();

        public string WriteSwap(string outputDirectory, Mutant mutant, CompiledAssembly assembly, NativeTestRun run, ReferenceVerdict verdict) =>
            Path.Combine(outputDirectory, "result.json");
    }

    /// <summary>この経路が呼ばない port の代役</summary>
    private sealed class Unused : IReferenceMutants, INativeTestRuns
    {
        public IReadOnlyList<ReferenceMutant> Enumerate(CscInvocation sut, IReadOnlySet<string> documents, IReadOnlyList<string>? operators = null) =>
            throw new NotSupportedException();

        public Task<NativeTestRun> RunAsync(NativeTestLaunch launch, IReadOnlyList<string> uids, string resultsDirectory, string? publishedDirectory,
            TimeSpan timeout, CancellationToken cancellation) => throw new NotSupportedException();

        public Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(NativeTestLaunch launch, IReadOnlyList<string> uids) =>
            throw new NotSupportedException();

        public Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(NativeTestLaunch launch, IReadOnlyList<string> uids) =>
            throw new NotSupportedException();
    }
}
