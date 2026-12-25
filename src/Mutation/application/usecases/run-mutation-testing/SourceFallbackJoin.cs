using System.Diagnostics;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>検査器の拒否、差し替えの判定、増分 build の判定の合流</summary>
    /// <param name="engine">基準経路。使えなければ不在</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="fast">単体検査前の対象結果</param>
    /// <param name="artifact">高速経路の生成成果</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="probed">検査器の結果</param>
    /// <param name="swapped">差し替えで判定した変異の判定、報告、検出の行</param>
    /// <param name="batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
    /// <param name="total">単体検査全体の計測</param>
    /// <returns>単体検査を合流した対象結果</returns>
    private static async Task<TargetResult> JoinAsync(
        ReplayReference? engine, PipelineSession session, PreparedTarget target, TargetResult fast, MutatedArtifact artifact, Mutant[] candidates,
        IReadOnlyDictionary<MutantId, CompilerBranch> probed, IReadOnlyDictionary<MutantId, (MutantVerdict Verdict, string Report, DetectionRow? Row)> swapped,
        string batch, Stopwatch total)
    {
        var join = new SourceJoin(session, fast);
        var rebuilding = candidates.Where(mutant => probed.GetValueOrDefault(mutant.Id) is not CompilerBranch.Rejected && !swapped.ContainsKey(mutant.Id)).ToArray();
        var progress = new StageProgress(session, rebuilding.Length, (done, all) => new RunProgress.SourceRebuilt(done, all));
        using var shared = Share(engine, session, target, rebuilding, batch, fast.Tests);
        foreach (var mutant in candidates)
        {
            join.SourceIds.Add(mutant.Id);
            if (swapped.TryGetValue(mutant.Id, out var swap))
            {
                join.Observed(mutant.Id, swap.Verdict, swap.Report, swap.Row, "差し替えた assembly で全テストの完了を観測できない");
                join.Timings.Add(new MutantTiming(mutant.Id, 0, swap.Row?.Planned.Count ?? 0, true));
            }
            else if (probed.GetValueOrDefault(mutant.Id) is CompilerBranch.Rejected rejected)
            {
                join.Verdicts[mutant.Id] = new MutantVerdict.CompileError(rejected.Detail);
                join.Reports[mutant.Id] = Relative(session, engine!.WriteProbe(Placement(session, batch, mutant.Id.Value.ToString(CultureInfo.InvariantCulture)).Output, mutant, rejected));
                join.ProbeIds.Add(mutant.Id);
                join.Timings.Add(new MutantTiming(mutant.Id, 0, 0, true));
            }
            else
            {
                var start = Stopwatch.GetTimestamp();
                var (verdict, judged) = await RunAsync(engine, shared, session, target, mutant, batch, fast.Tests).ConfigureAwait(false);
                var observation = judged?.Observation;
                var row = observation is { Mutated: not null } && verdict is MutantVerdict.Survived or MutantVerdict.Killed ? Evidence(observation, join.Tests, join.Roster, judged!.RosterPositions) : null;
                join.Observed(mutant.Id, verdict, judged?.ReportPath, row, "単体変異で全テストの完了を観測できない");
                join.Timings.Add(new MutantTiming(mutant.Id, Stopwatch.GetElapsedTime(start).TotalMilliseconds, observation?.Mutated?.Results.Count ?? 0, true));
                progress.Step();
            }
        }

        return fast with
        {
            Mutants = [.. fast.Mutants, .. artifact.SourceOnly], Verdicts = join.Verdicts, Tests = join.Tests, Detections = join.Rows,
            MutantTimings = join.Timings, Timings = fast.Timings with { TestingMs = fast.Timings.TestingMs + total.Elapsed.TotalMilliseconds },
            SourceMutantIds = join.SourceIds,
            ProbeMutantIds = join.ProbeIds,
            ProbeUnavailable = probed.Where(pair => pair.Value is CompilerBranch.Unavailable)
                .ToDictionary(pair => pair.Key, pair => ((CompilerBranch.Unavailable)pair.Value).Reason),
            SourceEvidence = join.Reports,
        };
    }

    /// <summary>単体検査の判定、検出の行、根拠、時間の集まり</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="fast">単体検査前の対象結果</param>
    private sealed class SourceJoin(PipelineSession session, TargetResult fast)
    {
        /// <summary>変異ごとの判定</summary>
        public Dictionary<MutantId, MutantVerdict> Verdicts { get; } = new(fast.Verdicts);

        /// <summary>変異ごとの検出の行</summary>
        public Dictionary<MutantId, DetectionRow> Rows { get; } = new(fast.Detections);

        /// <summary>元の名簿。元の名簿に対応しない単体結果のテストを足す</summary>
        public List<TestCaseInfo> Tests { get; } = [.. fast.Tests];

        /// <summary>変異ごとの時間</summary>
        public List<MutantTiming> Timings { get; } = [.. fast.MutantTimings];

        /// <summary>単体の source で判定した変異</summary>
        public HashSet<MutantId> SourceIds { get; } = [];

        /// <summary>検査器の拒否で判定した変異</summary>
        public HashSet<MutantId> ProbeIds { get; } = [];

        /// <summary>変異ごとの根拠の報告の相対 path</summary>
        public Dictionary<MutantId, string> Reports { get; } = [];

        /// <summary>元の名簿に対応しない単体結果の識別子から足したテストの位置への対応</summary>
        public Dictionary<string, TestIndex> Roster { get; } = new(StringComparer.Ordinal);

        /// <summary>テストを実行した変異の判定、根拠、検出の行の記録</summary>
        /// <param name="id">変異</param>
        /// <param name="verdict">判定</param>
        /// <param name="report">根拠の報告の path。無ければ不在</param>
        /// <param name="row">検出の行。観測できなければ不在</param>
        /// <param name="incomplete">検出行列を求めた走行で全テストの完了を観測できないときの理由</param>
        public void Observed(MutantId id, MutantVerdict verdict, string? report, DetectionRow? row, string incomplete)
        {
            Verdicts[id] = verdict;
            if (report is not null)
            {
                Reports[id] = Relative(session, report);
            }
            if (row is null || verdict is not (MutantVerdict.Survived or MutantVerdict.Killed))
            {
                return;
            }
            if (session.Request.Execution.DetectionMatrix && !row.IsComplete)
            {
                Verdicts[id] = Unknown(incomplete);
            }
            Rows[id] = row;
        }
    }
}
