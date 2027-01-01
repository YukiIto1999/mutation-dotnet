using System.Collections.Concurrent;
using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>配備済みのテスト出力と検査器が書く変異の assembly を置いた一時の対象</summary>
    private sealed class Stage : IDisposable
    {
        /// <summary>元の一括実行の所要</summary>
        public const double BatchMs = 10;

        private readonly string root = Directory.CreateTempSubdirectory("swap-facts-").FullName;
        private readonly Mutant[] mutants;

        /// <summary>変異ごとに検査器が書く assembly と pdb の中身を決めた対象</summary>
        /// <param name="emitted">連番 1 からの変異ごとの assembly の中身と pdb の中身(pdb を書かなければ不在)</param>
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
            mutants = emitted
                .Select(
                    (_, i) =>
                        new Mutant(
                            new MutantId(i + 1),
                            "BinaryOperatorMutator",
                            Path.Combine(root, "Rules.cs"),
                            new SourceSpan(1, 1, 1, 6),
                            "a + b",
                            "a - b",
                            false
                        )
                        {
                            ReferenceKey = $"key-{i + 1}",
                            SourceEdit = new SourcePatch(0, 5, "a - b"),
                            SourceDocumentSha256 = "00",
                        }
                )
                .ToArray();
            Builds = new ProbingBuilds(this, emitted);
        }

        /// <summary>配備済みのテスト出力</summary>
        public string Deployed => Path.Combine(root, "deployed");

        /// <summary>配備済みのテスト出力の隣に残ったもの</summary>
        public IEnumerable<string> Beside =>
            Directory.EnumerateFileSystemEntries(root, "deployed.mutation-*");

        /// <summary>検査器が作り直した利用側の assembly の中身(利用側が変わらなければ不在)</summary>
        public string? Consumer { get; init; }

        /// <summary>strict の同時検査数</summary>
        public int Lanes { get; init; } = 1;

        /// <summary>元の実行の常駐メモリの最大(測れなければ不在)</summary>
        public long? HostPeakBytes { get; init; }

        /// <summary>走行の判定の厳密さ</summary>
        public VerificationMode Mode { get; init; } = VerificationMode.Strict;

        /// <summary>走行の取り消し</summary>
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>build と検査器の代役</summary>
        public ProbingBuilds Builds { get; }

        /// <summary>作業領域の代役</summary>
        public Workspaces Workspaces { get; } = new();

        /// <summary>差し替えたテスト出力を実行する worker の代役</summary>
        public Runs Runs { get; } = new();

        /// <summary>単体検査の段の進行の出来事(振り分けの一行は除外)</summary>
        public ConcurrentQueue<RunProgress> Progress { get; } = new();

        /// <summary>確定するたびに追記された判定</summary>
        public ConcurrentQueue<(MutantId Id, MutantVerdict Verdict)> Settled { get; } = new();

        /// <summary>単体検査の候補の振り分け</summary>
        public RunProgress.SourceRouted? Routed { get; private set; }

        /// <summary>全変異を単体ソースの候補とした対象の単体検査</summary>
        public Task<TargetResult> CompleteAsync()
        {
            TestCaseInfo[] tests =
            [
                new TestCaseInfo(new TestIndex(0), "Calc.Add", BatchMs, TestId),
            ];
            var projects = new TargetProjects(
                Path.Combine(root, "Target.csproj"),
                Path.Combine(root, "Tests.csproj"),
                "Debug"
            );
            var target = new Target(projects, Path.Combine(Deployed, "Tests.dll"))
            {
                Subject = new CscInvocation(projects.ProjectPath, [], "obj/Target.dll"),
                SubjectBinlog = Path.Combine(root, "build.binlog"),
            };
            var state = new TargetResult(
                "Target",
                mutants,
                new Dictionary<MutantId, MutantVerdict>(),
                tests,
                TargetTimings.None,
                [],
                0,
                new Dictionary<MutantId, DetectionRow>()
            );
            var engine = new ReplayReference(
                Workspaces,
                Builds,
                new Unused(),
                new Unused(),
                new Reports()
            );
            return SourceFallback.CompleteAsync(
                engine,
                Runs,
                Session(projects),
                target,
                state,
                mutants,
                Baseline(tests),
                (id, verdict) => Settled.Enqueue((id, verdict))
            );
        }

        /// <summary>元の一括実行の所要と常駐メモリを測った元のテストの基準</summary>
        private BaselineProfile Baseline(TestCaseInfo[] tests) =>
            new(
                tests,
                new TestRoster(
                    [.. tests.Select(test => test.Id!)],
                    [.. tests.Select(_ => (long)BatchMs)]
                ),
                new CoverageMap(
                    new Dictionary<MutantId, IReadOnlyList<TestIndex>>(),
                    new HashSet<MutantId>(),
                    null
                ),
                BatchMs
            )
            {
                HostPeakBytes = HostPeakBytes,
            };

        /// <summary>この対象の厳密さと同時検査数で走り振り分けの一行は Routed に分けて残りの進行は Progress に分ける走行</summary>
        private PipelineSession Session(TargetProjects projects)
        {
            var execution = new ExecutionSettings(1, false, false, false, Mode)
            {
                StrictConcurrency = Lanes,
            };
            var request = new RunRequest(
                [projects],
                new MutationSelection([], null, false, [], []),
                execution,
                Path.Combine(root, "out"),
                false
            );
            return new PipelineSession(
                request,
                new RunLayout(Path.Combine(root, "out"), request.Selection),
                new WorkerHost("dotnet", "worker.dll"),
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
                },
                Cancellation.Token
            );
        }

        public void Dispose()
        {
            Cancellation.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>生成を使わない準備済みの対象</summary>
    private sealed record Target(TargetProjects Request, string TestAssemblyPath)
        : PreparedTarget(Request, TestAssemblyPath, "Target", UnverifiedInputs.Identity, null)
    {
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        ) => throw new NotSupportedException();
    }
}
