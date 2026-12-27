using System.Collections.ObjectModel;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一括生成で判定できない候補だけを、同じ鍵の単体ソースと native runner の観測で確定する</summary>
/// <remarks>
/// 先に、対象を compile した build の csc と同じ compiler の検査器で、作業領域を作らずに編集の compile の失敗を確かめ、受け入れた変異の assembly を書かせる。
/// 変異で変わる全ての assembly を検査器が書けた変異は、配備済みのテスト出力のそれらを差し替えて全テストを実行して判定する。
/// 残った対象外でない鍵付きの候補があれば、対象の元の build と全テストの実行を一度だけ行い、各候補は同じ作業領域で編集を当てた増分 build で判定する
/// </remarks>
internal static partial class SourceFallback
{
    /// <summary>単体検査と配備済みの元のテストの対照の子 process 一つの期限の下限</summary>
    private static readonly TimeSpan MinimumTimeout = TimeSpan.FromMinutes(10);

    /// <summary>子 process 一つの期限に取る、この走行の build の所要時間の倍数</summary>
    /// <remarks>基準経路は対象とテストを写した作業領域で一から build するので、走行の build と同じ負荷のもとで同程度かかる</remarks>
    private const int BuildMultiple = 3;

    /// <summary>単体検査と配備済みの元のテストの対照の子 process 一つの期限。下限と、この走行の build の所要時間の倍数の大きい方</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <returns>子 process 一つの期限</returns>
    internal static TimeSpan Timeout(PipelineSession session) =>
        session.BuildElapsed * BuildMultiple is var scaled && scaled > MinimumTimeout
            ? scaled
            : MinimumTimeout;

    /// <summary>単体の source での候補の判定と、対象結果への合流</summary>
    /// <param name="engine">基準経路。使えなければ不在</param>
    /// <param name="workerRuns">差し替えたテスト出力を実行する worker の起動</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="state">これまでの判定を持つ対象結果</param>
    /// <param name="candidates">この回で判定する一件以上の候補</param>
    /// <param name="baseline">全件が成功した元の全テストの観測</param>
    /// <param name="record">確定した判定の追記先。複数の lane から呼ぶ</param>
    /// <returns>候補の判定を足した対象結果</returns>
    public static async Task<TargetResult> CompleteAsync(
        ReplayReference? engine,
        IWorkerRuns workerRuns,
        PipelineSession session,
        PreparedTarget target,
        TargetResult state,
        Mutant[] candidates,
        BaselineProfile baseline,
        Action<MutantId, MutantVerdict> record
    )
    {
        var batch = $"source/{Guid.NewGuid():N}";
        var emit = Path.Combine(session.Layout.WorkDirectory, "emit", Guid.NewGuid().ToString("N"));
        try
        {
            var probed = await ProbeAsync(engine, session, target, candidates, emit, record)
                .ConfigureAwait(false);
            var compiled = candidates
                .Select(mutant =>
                    (
                        Mutant: mutant,
                        Branch: probed.GetValueOrDefault(mutant.Id) as ProbeOutcome.Emitted
                    )
                )
                .Where(pair => pair.Branch is not null)
                .Select(pair => (pair.Mutant, pair.Branch!.Outputs))
                .ToArray();
            IReadOnlyDictionary<
                MutantId,
                (MutantVerdict Verdict, string Report, DetectionRow? Row)
            > swapped = ReadOnlyDictionary<
                MutantId,
                (MutantVerdict Verdict, string Report, DetectionRow? Row)
            >.Empty;
            string? absence = null;
            if (compiled.Length > 0)
            {
                (swapped, absence) = await SwapAsync(
                        Swapping(engine!, workerRuns, session, target, baseline, batch),
                        compiled,
                        record
                    )
                    .ConfigureAwait(false);
            }

            session.Progress(Routed(session, candidates, probed, swapped, absence));
            return await JoinAsync(
                    engine,
                    session,
                    target,
                    state,
                    candidates,
                    baseline.Tests,
                    probed,
                    swapped,
                    batch,
                    record
                )
                .ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(emit))
            {
                Directory.Delete(emit, recursive: true);
            }
        }
    }

    /// <summary>単体検査の一つの段の、終えた件数の進行の間引いた通知</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="total">この段で扱う候補の件数</param>
    /// <param name="describe">終えた件数と総数からの出来事</param>
    private sealed class StageProgress(
        PipelineSession session,
        int total,
        Func<int, int, RunProgress> describe
    )
    {
        /// <summary>終えた件数を伝える間引き</summary>
        private readonly ProgressCadence cadence = new(total, TimeProvider.System);

        /// <summary>終えた件数</summary>
        private int done;

        /// <summary>一件を終えたことの加算と、区切りでの通知</summary>
        public void Step()
        {
            var count = Interlocked.Increment(ref done);
            if (cadence.Due(count))
            {
                session.Progress(describe(count, total));
            }
        }
    }

    /// <summary>報告の置き場からの、区切りを `/` にした相対 path</summary>
    private static string Relative(PipelineSession session, string path) =>
        Path.GetRelativePath(session.Layout.ReportsDirectory, path)
            .Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>対象外でない鍵付きの候補が共有する元の build の遅延の持ち主。該当する候補が無ければ元の build を開かない</summary>
    /// <param name="engine">基準経路。使えなければ不在</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="target">準備済みの対象</param>
    /// <param name="candidates">単体の source で判定する候補</param>
    /// <param name="batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
    /// <param name="observed">元の名簿。worker の観測か配備済みのテストの native 実行</param>
    /// <returns>候補群か、基準経路なしで不在</returns>
    private static SourceCohort? Share(
        ReplayReference? engine,
        PipelineSession session,
        PreparedTarget target,
        IEnumerable<Mutant> candidates,
        string batch,
        IReadOnlyList<TestCaseInfo> observed
    )
    {
        if (engine is null)
        {
            return null;
        }

        var members = new List<CohortMember>();
        var positions = new Dictionary<MutantId, int>();
        foreach (var mutant in candidates)
        {
            if (Excluded(session, mutant) || mutant.ReferenceKey is not { } key)
            {
                continue;
            }
            positions.Add(mutant.Id, members.Count);
            var (report, intermediates) = Placement(
                session,
                batch,
                mutant.Id.Value.ToString(CultureInfo.InvariantCulture)
            );
            members.Add(
                new CohortMember(key, mutant.FilePath, mutant.OperatorName, report, intermediates)
            );
        }

        var (output, diagnostics) = Placement(session, batch, "baseline");
        var request = new ReferenceRequest(
            target.Request,
            [],
            null,
            output,
            null,
            [],
            Timeout(session),
            false
        )
        {
            DiagnosticOutput = diagnostics,
            ObservedTests = observed,
            ReferencedProjects = target.ReferencedProjects,
            OutputRoot = session.Request.OutputDirectory,
            OmittedIgnored = session.Request.Execution.OmittedIgnored,
            RosterSelection = RosterSelection(session, observed),
        };
        return new SourceCohort(engine, request, members, positions);
    }

    /// <summary>単体検査一件、共有の元の build、配備済みの元のテストの対照の、報告の出力先と報告が参照しない中間物の置き場</summary>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="batch">報告の置き場の中の、この対象の単体検査の相対 path</param>
    /// <param name="name">変異の連番か、共有の元の build か配備済みの対照の名前</param>
    /// <returns>報告の置き場の下の出力先と、今回専用の中間物の置き場があればその下の置き場</returns>
    internal static (string Output, string? Diagnostics) Placement(
        PipelineSession session,
        string batch,
        string name
    )
    {
        var relative = $"{batch}/{name}";
        return (
            Path.Combine(session.Layout.ReportsDirectory, relative),
            session.Layout.ScratchDirectory is { } scratch ? Path.Combine(scratch, relative) : null
        );
    }

    /// <summary>trait で除いたテストがあるときに、単体の実行を元の名簿に絞る識別子。除外が無ければ不在で全件を走らせる</summary>
    private static string[]? RosterSelection(
        PipelineSession session,
        IReadOnlyList<TestCaseInfo> observed
    ) =>
        session.Request.Execution.ExcludedTestTraits.IsEmpty
            ? null
            : [.. observed.Select(test => test.Id).OfType<string>()];

    /// <summary>static 初期化文脈の除外を指定した走行で、判定から外す変異か</summary>
    internal static bool Excluded(PipelineSession session, Mutant mutant) =>
        session.Request.Execution.ExcludeStatic && mutant.InStaticContext;

    /// <summary>単体の source から変異の build を作り、共有した元の build と比べた判定</summary>
    /// <param name="shared">元の build を共有する候補群。基準経路が無いか、再現できる候補が無ければ不在</param>
    /// <param name="session">実行で共有する文脈</param>
    /// <param name="mutant">判定する変異</param>
    /// <param name="observed">元の名簿。worker の観測か配備済みのテストの native 実行</param>
    /// <returns>判定と、build とテストまで進んだ場合の観測</returns>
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

    /// <summary>TRX 識別子の報告用名前空間。配備済みのテストの元の名簿と、元の名簿に対応しない単体結果が使う</summary>
    internal static string ReportId(string id) => $"reference/trx/{id}";

    /// <summary>単体結果の、根拠を保った互換判定への写像。変異で増えたテストは元の名簿に無いので、TRX の識別子のまま記す</summary>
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

    /// <summary>元で実行された名簿に、変異下で観測した全失敗と未完了を対応させる</summary>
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

    /// <summary>基準経路で確認できなかった結果。score の分母から外し、完了とはしない</summary>
    private static MutantVerdict.Unjudged Unknown(string reason) =>
        new(new UnjudgedCause.RunnerFailure(reason));
}
