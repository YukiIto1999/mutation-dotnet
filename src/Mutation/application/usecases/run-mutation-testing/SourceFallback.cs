using System.Diagnostics;
using System.Globalization;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>一括生成で判定できない候補だけを、同じ鍵の単体ソースと native runner の観測で確定する</summary>
internal static class SourceFallback
{
    /// <summary>単体の検査結果と実行記録の合流。高速経路で確定した変異は実行し直さない</summary>
    public static async Task<TargetResult> CompleteAsync(ReplayReference? engine, PipelineSession session, PreparedTarget target, TargetResult fast, MutatedArtifact artifact)
    {
        if (artifact.SourceOnly.Count == 0 && artifact.CompileErrorIds.Count == 0)
        {
            return fast;
        }

        var total = Stopwatch.StartNew();
        var verdicts = new Dictionary<MutantId, MutantVerdict>(fast.Verdicts);
        var rows = new Dictionary<MutantId, DetectionRow>(fast.Detections);
        var tests = fast.Tests.ToList();
        var timings = fast.MutantTimings.ToList();
        var sourceIds = new HashSet<MutantId>();
        var evidence = new Dictionary<MutantId, string>();
        var batch = $"source/{Guid.NewGuid():N}";
        var roster = new Dictionary<string, TestIndex>(StringComparer.Ordinal);
        var candidates = artifact.Mutants.Where(mutant => artifact.CompileErrorIds.Contains(mutant.Id)).Concat(artifact.SourceOnly);
        foreach (var mutant in candidates)
        {
            sourceIds.Add(mutant.Id);
            var start = Stopwatch.GetTimestamp();
            var relative = $"{batch}/{mutant.Id.Value.ToString(CultureInfo.InvariantCulture)}";
            var output = Path.Combine(session.Layout.ReportsDirectory, relative);
            var diagnostics = session.Layout.ScratchDirectory is { } scratch ? Path.Combine(scratch, relative) : null;
            var (verdict, judged) = await RunAsync(engine, session, target, mutant, output, diagnostics).ConfigureAwait(false);
            var observation = judged?.Observation;
            verdicts[mutant.Id] = verdict;
            if (judged is not null)
            {
                evidence[mutant.Id] = Path.GetRelativePath(session.Layout.ReportsDirectory, judged.ReportPath).Replace(Path.DirectorySeparatorChar, '/');
            }
            if (observation is { Mutated: not null } && verdict is MutantVerdict.Survived or MutantVerdict.Killed)
            {
                var row = Evidence(observation, tests, roster);
                if (session.Request.Execution.DetectionMatrix && !row.IsComplete)
                {
                    verdicts[mutant.Id] = Unknown("単体変異で全テストの完了を観測できない");
                }
                rows[mutant.Id] = row;
            }
            timings.Add(new MutantTiming(mutant.Id, Stopwatch.GetElapsedTime(start).TotalMilliseconds, observation?.Mutated?.Results.Count ?? 0, true));
        }

        return fast with
        {
            Mutants = [.. fast.Mutants, .. artifact.SourceOnly], Verdicts = verdicts, Tests = tests, Detections = rows,
            MutantTimings = timings, Timings = fast.Timings with { TestingMs = fast.Timings.TestingMs + total.Elapsed.TotalMilliseconds },
            SourceMutantIds = sourceIds,
            SourceEvidence = evidence,
        };
    }

    /// <summary>単体の source から元と変異の build を作り直し、独立した実行の結果を採る</summary>
    private static async Task<(MutantVerdict, ReferenceOutcome.Judged?)> RunAsync(
        ReplayReference? engine, PipelineSession session, PreparedTarget target, Mutant mutant, string output, string? diagnostics)
    {
        if (session.Cancellation.IsCancellationRequested)
        {
            return (new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()), null);
        }
        if (session.Request.Execution.ExcludeStatic && mutant.InStaticContext)
        {
            return (new MutantVerdict.Ignored(), null);
        }
        if (engine is null || mutant.ReferenceKey is not { } key)
        {
            return (Unknown("単体の source でこの変異を再現できない"), null);
        }

        var request = new ReferenceRequest(target.Request, [], null, output, key, [], TimeSpan.FromMinutes(10), false)
        {
            Operators = [mutant.OperatorName],
            SelectedDocument = mutant.FilePath,
            DiagnosticOutput = diagnostics,
        };
        var result = await engine.ExecuteAsync(request, _ => { }, session.Cancellation).ConfigureAwait(false);
        if (session.Cancellation.IsCancellationRequested)
        {
            return (new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()), null);
        }
        if (result.IsFailed(out var failed, out var value))
        {
            return (Unknown($"{failed.Failure.Stage}: {failed.Failure.Detail}"), null);
        }
        if (value is not ReferenceOutcome.Judged { Observation: { } observation } judged)
        {
            return (Unknown("単体実行の観測が無い"), null);
        }
        return (Convert(observation.Verdict), judged);
    }

    /// <summary>ソース経路の TRX 識別子は worker の framework 固有 UID と別の名前空間に置く</summary>
    private static string ReportId(string id) => $"reference/trx/{id}";

    /// <summary>単体結果の、根拠を保った互換判定への写像</summary>
    private static MutantVerdict Convert(ReferenceVerdict verdict) => verdict switch
    {
        ReferenceVerdict.Killed killed => new MutantVerdict.Killed(ReportId(killed.By[0].TestId)),
        ReferenceVerdict.Survived => new MutantVerdict.Survived(),
        ReferenceVerdict.CompileError => new MutantVerdict.CompileError(),
        ReferenceVerdict.Unjudged unknown => Unknown($"{unknown.Reason}: {unknown.Detail}"),
    };

    /// <summary>元で実行された名簿に、変異下で観測した全失敗と未完了を対応させる</summary>
    private static DetectionRow Evidence(ReferenceResult observation, List<TestCaseInfo> tests, Dictionary<string, TestIndex> roster)
    {
        var planned = new List<TestIndex>();
        var failed = new List<TestIndex>();
        var missing = new List<TestIndex>();
        var after = observation.Mutated?.Results.ToDictionary(test => test.TestId, StringComparer.Ordinal);
        foreach (var original in observation.Baseline.Results.Where(test => test.Outcome == NativeTestOutcome.Passed))
        {
            if (!roster.TryGetValue(original.TestId, out var index))
            {
                index = new TestIndex(tests.Count);
                roster.Add(original.TestId, index);
                tests.Add(new TestCaseInfo(index, original.Name, 0, true, ReportId(original.TestId)) { NativeId = original.TestId });
            }
            planned.Add(index);
            switch (after?.GetValueOrDefault(original.TestId)?.Outcome)
            {
                case NativeTestOutcome.Failed: failed.Add(index); break;
                case NativeTestOutcome.Passed: break;
                default: missing.Add(index); break;
            }
        }
        return new DetectionRow(planned, failed, missing);
    }

    /// <summary>基準経路で確認できなかった結果。score の分母から外し、完了とはしない</summary>
    private static MutantVerdict.Unjudged Unknown(string reason) => new(new UnjudgedCause.RunnerFailure(reason));
}
