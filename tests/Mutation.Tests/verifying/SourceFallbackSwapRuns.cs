using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>lane の対象 assembly の中身で結末を決めて実行ごとに lane の assembly と pdb の中身を記録する worker の代役</summary>
    private sealed class Runs : IWorkerRuns
    {
        /// <summary>"slow" の変異の所要(元の実行から決めた予算には収まらない値)</summary>
        public const double SlowMs = 100_000;

        /// <summary>元の bytes の対照が成功したときの所要</summary>
        public double ControlMs { get; set; } = Stage.BatchMs;

        /// <summary>"tight" の変異が使う常駐メモリ(元の実行から決めた上限には収まらない量)</summary>
        public const long TightBytes = 4L << 30;

        /// <summary>元の bytes の対照での常駐メモリの最大(測れなければ不在)</summary>
        public long? ControlPeakBytes { get; set; }

        /// <summary>実行ごとに起動情報が課した常駐メモリの上限(課さなければ不在)</summary>
        public List<long?> MemoryLimits { get; } = [];

        /// <summary>元の bytes の対照が元の名簿と違うテストだけを走らせて成功したことにする結末の名前</summary>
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

        /// <summary>期限切れの後に測る元の bytes の対照の結末</summary>
        public string Control { get; set; } = nameof(NativeTestCompletion.Passed);

        /// <summary>写しごとに元の bytes で行う最初の実行の結末(差し替えの前に写しを確かめる実行)</summary>
        public string Displaced { get; set; } = nameof(NativeTestCompletion.Passed);

        /// <summary>最初の実行が Displaced の結末になる写しの名前の末尾(空なら全ての写し)</summary>
        public string DisplacedLane { get; set; } = "";

        /// <summary>実行ごとの lane の対象 assembly と pdb の中身(pdb が無ければ空)</summary>
        public List<(string Assembly, string Symbols)> Seen { get; } = [];

        /// <summary>各実行が始まる前の lane の全 file の相対 path と中身</summary>
        public List<string> Lanes { get; } = [];

        /// <summary>テストが自分の出力 directory の file を追加・書き換え・削除したことにするかどうかの設定</summary>
        public bool Litters { get; set; }

        /// <summary>実行ごとの起動情報による strict 指定の有無</summary>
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
            var control = Record(launch, lane, assembly);

            OnRun();

            if (Litters)
            {
                Litter(lane);
            }

            return Task.FromResult(
                RunOutcomes.ForMutant(assembly, launch, budgetMs) ?? ControlRun(control, budgetMs)
            );
        }

        /// <summary>
        /// 実行一件の lane の中身と起動情報の記録
        /// 返すのはこの実行に当てる元の bytes の結末
        /// </summary>
        private string Record(WorkerLaunchPlan launch, string lane, string assembly)
        {
            var pdb = Path.Combine(lane, "Target.pdb");
            var files = Directory
                .GetFiles(lane, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(file =>
                    $"{Path.GetRelativePath(lane, file).Replace('\\', '/')}={File.ReadAllText(file)}"
                );
            lock (Seen)
            {
                var control = visited.Add(lane) ? First(lane) : Control;
                Seen.Add((assembly, File.Exists(pdb) ? File.ReadAllText(pdb) : ""));
                Lanes.Add(string.Join('\n', files));
                Strict.Add(launch.Strict);
                MemoryLimits.Add(launch.MemoryLimitBytes);
                return control;
            }
        }

        /// <summary>テストが自分の出力 directory に残す file の追加・書き換え・削除</summary>
        private static void Litter(string lane)
        {
            File.AppendAllText(Path.Combine(lane, "Tests.dll"), "-changed");
            Directory.Delete(Path.Combine(lane, "data"), recursive: true);
            Directory.CreateDirectory(Path.Combine(lane, "cache", "deep"));
            File.WriteAllText(Path.Combine(lane, "cache", "deep", "entry.bin"), "cached");
            File.WriteAllText(Path.Combine(lane, "run.log"), "ran");
        }

        /// <summary>変異の assembly の中身では決まらず元の bytes の結末に従う実行の結末</summary>
        private NativeTestRun ControlRun(string control, double budgetMs) =>
            control switch
            {
                nameof(NativeTestCompletion.TimedOut) => RunOutcomes.TimedOut(budgetMs),
                nameof(NativeTestCompletion.Cancelled) => RunOutcomes.Unfinished(
                    new NativeTestCompletion.Cancelled(),
                    Stage.BatchMs
                ),
                nameof(NativeTestCompletion.Abnormal) => RunOutcomes.Unfinished(
                    new NativeTestCompletion.Abnormal("host が落ちた"),
                    Stage.BatchMs
                ),
                nameof(NativeTestCompletion.TestsFailed) => RunOutcomes.Ran(
                    new NativeTestCompletion.TestsFailed(1),
                    NativeTestOutcome.Failed,
                    Stage.BatchMs
                ),
                OtherRoster => RunOutcomes.OtherRoster(),
                _ => RunOutcomes.Ran(
                    new NativeTestCompletion.Passed(),
                    NativeTestOutcome.Passed,
                    ControlMs
                ) with
                {
                    PeakBytes = ControlPeakBytes,
                },
            };

        /// <summary>写しごとの最初の実行に当てる元の bytes の結末</summary>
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
}
