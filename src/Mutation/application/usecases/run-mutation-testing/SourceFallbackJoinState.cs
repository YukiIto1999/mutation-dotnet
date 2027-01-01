using System.Collections.ObjectModel;
using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>単体検査の判定・検出の行・根拠・時間の集まり</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="observedCount">
    /// 元の名簿の件数
    /// 元の名簿の件数より後ろのテストは前の回の単体結果が足したもの
    /// </param>
    private sealed class SourceJoin(PipelineSession session, TargetResult state, int observedCount)
    {
        /// <summary>変異ごとの判定</summary>
        public Dictionary<MutantId, MutantVerdict> Verdicts { get; } = new(state.Verdicts);

        /// <summary>変異ごとの検出の行</summary>
        public Dictionary<MutantId, DetectionRow> Rows { get; } = new(state.Detections);

        /// <summary>
        /// 元の名簿
        /// 元の名簿に対応しない単体結果のテストの追加
        /// </summary>
        public List<TestCaseInfo> Tests { get; } = [.. state.Tests];

        /// <summary>変異ごとの時間</summary>
        public List<MutantTiming> Timings { get; } = [.. state.MutantTimings];

        /// <summary>検査器の拒否で判定した変異</summary>
        public HashSet<MutantId> ProbeIds { get; } =
        [.. state.ProbeMutantIds ?? ReadOnlySet<MutantId>.Empty];

        /// <summary>変異ごとの根拠の報告の相対 path</summary>
        public Dictionary<MutantId, string> Reports { get; } =
            new(state.SourceEvidence ?? ReadOnlyDictionary<MutantId, string>.Empty);

        /// <summary>元の名簿に対応しない単体結果の識別子から足したテストの位置への対応</summary>
        public Dictionary<string, TestIndex> Roster { get; } =
            state
                .Tests.Skip(observedCount)
                .ToDictionary(test => test.NativeId!, test => test.Index, StringComparer.Ordinal);

        /// <summary>テストを実行した変異の判定・根拠・検出の行の記録</summary>
        /// <param name="id">変異</param>
        /// <param name="verdict">判定</param>
        /// <param name="report">根拠の報告の path(無ければ不在)</param>
        /// <param name="row">検出の行(観測できなければ不在)</param>
        /// <param name="incomplete">検出行列を求めた走行で全テストの完了を観測できないときの理由</param>
        public void Observed(
            MutantId id,
            MutantVerdict verdict,
            string? report,
            DetectionRow? row,
            string incomplete
        )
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

        /// <summary>差し替えで判定した変異の記録(時間は差し替えの段が持つので零)</summary>
        /// <param name="id">変異</param>
        /// <param name="swap">差し替えでの判定・根拠の報告の path・検出の行</param>
        public void Swapped(
            MutantId id,
            (MutantVerdict Verdict, string Report, DetectionRow? Row) swap
        )
        {
            Observed(
                id,
                swap.Verdict,
                swap.Report,
                swap.Row,
                "差し替えた assembly で全テストの完了を観測できない"
            );
            Timings.Add(new MutantTiming(id, 0, swap.Row?.Planned.Count ?? 0, true));
        }

        /// <summary>compile の検査器が拒否した変異の compile error としての記録</summary>
        /// <param name="id">変異</param>
        /// <param name="rejected">検査器の拒否</param>
        /// <param name="report">拒否の記録を書いた file の path</param>
        public void Rejected(MutantId id, ProbeOutcome.Rejected rejected, string report)
        {
            Verdicts[id] = new MutantVerdict.CompileError(rejected.Detail);
            Reports[id] = Relative(session, report);
            ProbeIds.Add(id);
            Timings.Add(new MutantTiming(id, 0, 0, true));
        }
    }
}
