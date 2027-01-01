using System.Diagnostics;
using Mutation.Domain;

namespace Mutation.Application;

internal static partial class SourceFallback
{
    /// <summary>共有した元の build に対する増分 build での一件の判定とその判定・根拠・検出の行・時間の記録</summary>
    /// <param name="shared">元の build を共有する候補群(基準経路が無いか再現できる候補が無ければ不在)</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="join">この回の単体検査の集まり</param>
    /// <param name="mutant">判定する変異</param>
    /// <param name="observed">元の名簿(観測が無ければ空)</param>
    /// <param name="record">確定した判定の追記先</param>
    private static async Task RebuildAsync(
        SourceCohort? shared,
        PipelineSession session,
        SourceJoin join,
        Mutant mutant,
        IReadOnlyList<TestCaseInfo> observed,
        Action<MutantId, MutantVerdict> record
    )
    {
        var start = Stopwatch.GetTimestamp();
        var (verdict, judged) = await RunAsync(shared, session, mutant, observed)
            .ConfigureAwait(false);
        var observation = judged?.Observation;
        var row =
            observation is { Mutated: not null }
            && verdict is MutantVerdict.Survived or MutantVerdict.Killed
                ? Evidence(observation, join.Tests, join.Roster, judged!.RosterPositions)
                : null;
        join.Observed(
            mutant.Id,
            verdict,
            judged?.ReportPath,
            row,
            "単体変異で全テストの完了を観測できない"
        );
        RecordSettled(record, mutant.Id, join.Verdicts[mutant.Id]);
        join.Timings.Add(
            new MutantTiming(
                mutant.Id,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                observation?.Mutated?.Results.Count ?? 0,
                true
            )
        );
    }

    /// <summary>単体の source から作った変異の build と共有した元の build との比較による判定</summary>
    /// <param name="shared">元の build を共有する候補群(基準経路が無いか再現できる候補が無ければ不在)</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="mutant">判定する変異</param>
    /// <param name="observed">
    /// 元の名簿
    /// worker の観測か配備済みのテストの native 実行
    /// </param>
    /// <returns>
    /// 判定
    /// build とテストまで進んだ場合の観測
    /// </returns>
    private static async Task<(MutantVerdict, ReferenceOutcome.Judged?)> RunAsync(
        SourceCohort? shared,
        PipelineSession session,
        Mutant mutant,
        IReadOnlyList<TestCaseInfo> observed
    )
    {
        if (session.Cancellation.IsCancellationRequested)
        {
            return (new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()), null);
        }
        if (Excluded(session, mutant))
        {
            return (new MutantVerdict.Ignored(), null);
        }
        if (shared is null || !shared.TryGetPosition(mutant.Id, out var index))
        {
            return (Unknown("単体の source でこの変異を再現できない"), null);
        }

        var result = await shared.JudgeAsync(index, session.Cancellation).ConfigureAwait(false);
        if (session.Cancellation.IsCancellationRequested)
        {
            return (new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()), null);
        }

        return result.IsFailed(out var failed, out var judged)
            ? (Unknown($"{failed.Failure.Stage}: {failed.Failure.Detail}"), null)
            : (Convert(judged.Verdict, observed, judged.RosterPositions), judged);
    }

    /// <summary>
    /// 単体結果から根拠を保った互換判定への写像
    /// 変異で増えたテストは元の名簿に無いので TRX の識別子のまま記録
    /// </summary>
    private static MutantVerdict Convert(
        ReferenceVerdict verdict,
        IReadOnlyList<TestCaseInfo> observed,
        IReadOnlyDictionary<string, int>? positions
    ) =>
        verdict switch
        {
            ReferenceVerdict.Killed killed
                when positions is not null
                    && positions.TryGetValue(killed.By[0].TestId, out var position) =>
                new MutantVerdict.Killed(observed[position].Id!),
            ReferenceVerdict.Killed killed => new MutantVerdict.Killed(
                ReportId(killed.By[0].TestId)
            )
            {
                KillerName = killed.By[0].Name,
            },
            ReferenceVerdict.Survived => new MutantVerdict.Survived(),
            ReferenceVerdict.CompileError rejected => new MutantVerdict.CompileError(
                rejected.Detail
            ),
            ReferenceVerdict.Unjudged unknown => Unknown($"{unknown.Reason}: {unknown.Detail}"),
        };

    /// <summary>変異下で観測した全失敗と未完了を元で実行された名簿に対応させる処理</summary>
    private static DetectionRow Evidence(
        ReferenceResult observation,
        List<TestCaseInfo> tests,
        Dictionary<string, TestIndex> roster,
        IReadOnlyDictionary<string, int>? positions
    )
    {
        var planned = new List<TestIndex>();
        var failed = new List<TestIndex>();
        var missing = new List<TestIndex>();
        var after = observation.Mutated?.Results.ToDictionary(
            test => test.TestId,
            StringComparer.Ordinal
        );
        foreach (
            var original in observation.Baseline.Results.Where(test =>
                test.Outcome == NativeTestOutcome.Passed
            )
        )
        {
            TestIndex index;
            if (positions is not null)
            {
                index = tests[positions[original.TestId]].Index;
            }
            else if (!roster.TryGetValue(original.TestId, out index))
            {
                index = new TestIndex(tests.Count);
                roster.Add(original.TestId, index);
                tests.Add(
                    new TestCaseInfo(index, original.Name, 0, ReportId(original.TestId))
                    {
                        NativeId = original.TestId,
                    }
                );
            }
            planned.Add(index);
            switch (after?.GetValueOrDefault(original.TestId)?.Outcome)
            {
                case NativeTestOutcome.Failed:
                    failed.Add(index);
                    break;
                case NativeTestOutcome.Passed:
                    break;
                default:
                    missing.Add(index);
                    break;
            }
        }
        return new DetectionRow(planned, failed, missing);
    }
}
