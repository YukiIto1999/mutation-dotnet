namespace Mutation.Domain;

/// <summary>同じ対象の compile を複数のテスト suite で検査した結果の、suite をまたいだ一つの結果への束ね</summary>
/// <remarks>
/// suite をまたいで同じ変異は一つの欠陥として数え、suite ごとの判定の平均や件数の和にしない。変異の同一性は file、範囲、演算子、元と置換の断片で決め、suite ごとの連番に頼らない
/// どれかの suite が検出すれば、その suite と検出したテストを証拠に検出とする
/// 生存は、組の全 suite がその変異の判定を確定し、どれも検出しなかったときだけにする。被覆なしは全 suite が被覆なしのときだけにする
/// 判定に至らなかった suite が残り、どの suite も検出していなければ、判定を確定できなかったものとして残し、どの suite が欠けたかを示す
/// 対象の compile が違う suite は同じ変異を検査していないので束ねない。compile が分からない失敗した suite は、組の全ての束ねで欠けた suite に数える
/// </remarks>
public static class SuiteAggregation
{
    /// <summary>走行の帰結の、suite の組ごとに束ねた帰結への置き換え</summary>
    /// <remarks>組に入らない対象の帰結はそのまま残す。束ねた帰結は組の先頭の位置に置き、判定に至らなかった suite の帰結はその後ろに残す</remarks>
    /// <param name="result">対象ごとの帰結を持つ確定結果。帰結は走行の対象の列と同じ順</param>
    /// <param name="groups">束ねる対象の組</param>
    /// <returns>組ごとに束ねた確定結果。組がなければ元の結果</returns>
    public static MutationRunResult Merge(
        MutationRunResult result,
        IReadOnlyList<SuiteGroup> groups
    )
    {
        if (groups.Count == 0)
        {
            return result;
        }

        var groupOf = groups
            .SelectMany(group => group.Members.Select(member => (member, group)))
            .ToDictionary(pair => pair.member, pair => pair.group);
        var outcomes = new List<TargetOutcome>(result.Outcomes.Count);
        for (var index = 0; index < result.Outcomes.Count; index++)
        {
            if (!groupOf.TryGetValue(index, out var group))
            {
                outcomes.Add(result.Outcomes[index]);
            }
            else if (group.Members[0] == index)
            {
                outcomes.AddRange(
                    Combine(
                        group,
                        [.. group.Members.Select(member => result.Outcomes[member])],
                        result.DetectionMatrixRequested
                    )
                );
            }
        }

        return result with
        {
            Outcomes = outcomes,
        };
    }

    /// <summary>組一つの帰結の、対象の compile ごとの束ねた結果と、判定に至らなかった suite の帰結への置き換え</summary>
    private static TargetOutcome[] Combine(
        SuiteGroup group,
        TargetOutcome[] members,
        bool detectionMatrix
    )
    {
        var failed = members.OfType<TargetOutcome.Failed>().ToArray();
        var completed = members.OfType<TargetOutcome.Completed>().ToArray();
        var unknown = completed.Where(outcome => outcome.Result.Subject is null).ToArray();
        var missing = failed
            .Select(outcome => outcome.Name)
            .Concat(unknown.Select(outcome => outcome.Name))
            .ToArray();
        var subjects = completed
            .Select(outcome => outcome.Result)
            .Where(suite => suite.Subject is not null)
            .GroupBy(suite => suite.Subject!, CompilationComparer.Instance)
            .ToArray();
        var combined = subjects.Select(subject =>
            CombineSubject(group.Name, subjects.Length, [.. subject], missing, detectionMatrix)
        );
        return [.. combined, .. failed, .. unknown];
    }

    /// <summary>同じ compile の帰結の集約または単独の帰結の保持</summary>
    private static TargetOutcome.Completed CombineSubject(
        string groupName,
        int subjectCount,
        TargetResult[] suites,
        string[] missing,
        bool detectionMatrix
    )
    {
        var name = subjectCount == 1 ? groupName : suites[0].Name;
        return new TargetOutcome.Completed(
            suites.Length == 1 && missing.Length == 0
                ? suites[0]
                : Combined(name, suites, missing, detectionMatrix)
        );
    }

    /// <summary>同じ対象の compile を検査した suite の結果の、変異ごとに suite をまたいだ判定を持つ一つの結果への束ね</summary>
    private static TargetResult Combined(
        string name,
        TargetResult[] suites,
        string[] missing,
        bool detectionMatrix
    )
    {
        var positions = new Dictionary<MutantKey, int>();
        var mutants = new List<Mutant>();
        foreach (var mutant in suites.SelectMany(suite => suite.Mutants))
        {
            var key = MutantKey.Of(mutant);
            if (positions.TryGetValue(key, out var position))
            {
                mutants[position] = mutants[position] with
                {
                    InStaticContext = mutants[position].InStaticContext || mutant.InStaticContext,
                };
                continue;
            }

            positions[key] = mutants.Count;
            mutants.Add(mutant with { Id = new MutantId(mutants.Count) });
        }

        var bySuite = suites.Select(MutantIds).ToArray();
        var verdicts = new Dictionary<MutantId, MutantVerdict>(mutants.Count);
        var rows = new Dictionary<MutantId, DetectionRow>();
        foreach (var (key, position) in positions)
        {
            var id = mutants[position].Id;
            var ids = bySuite.Select(map => map.GetValueOrDefault(key)).ToArray();
            verdicts.Add(
                id,
                Decide(
                    [
                        .. suites.Select(
                            (suite, i) =>
                                (
                                    suite.Name,
                                    ids[i] is { } found
                                        ? suite.Verdicts.GetValueOrDefault(found)
                                        : null
                                )
                        ),
                    ],
                    missing
                )
            );
            if (detectionMatrix)
            {
                rows.Add(id, SuiteTestEvidence.Merge(suites, ids, missing));
            }
        }
        return new TargetResult(
            name,
            mutants,
            verdicts,
            SuiteTestEvidence.Tests(suites),
            new TargetTimings(
                suites.Sum(suite => suite.Timings.MutateMs),
                suites.Sum(suite => suite.Timings.CompileMs),
                suites.Sum(suite => suite.Timings.BaselineMs),
                suites.Sum(suite => suite.Timings.TestingMs)
            ),
            [],
            suites.Sum(suite => suite.WorkerRestarts),
            rows
        )
        {
            Subject = suites[0].Subject,
            Suites = suites,
        };
    }

    /// <summary>一意の変異に対応する suite 内の連番の表</summary>
    private static Dictionary<MutantKey, MutantId?> MutantIds(TargetResult suite)
    {
        var ids = new Dictionary<MutantKey, MutantId?>(suite.Mutants.Count);
        foreach (var mutant in suite.Mutants)
        {
            var key = MutantKey.Of(mutant);
            if (!ids.TryAdd(key, mutant.Id))
            {
                ids[key] = null;
            }
        }

        return ids;
    }

    /// <summary>suite ごとの判定からの、suite をまたいだ一つの判定</summary>
    /// <param name="entries">suite の名前と、その suite の判定。その suite がこの変異を生成していなければ不在</param>
    /// <param name="missing">判定に至らなかった suite の名前</param>
    private static MutantVerdict Decide(
        (string Suite, MutantVerdict? Verdict)[] entries,
        string[] missing
    )
    {
        var witness = Array.Find(entries, entry => entry.Verdict is MutantVerdict.Killed);
        if (witness.Verdict is MutantVerdict.Killed killed)
        {
            return killed with
            {
                KillerTest = SuiteTestEvidence.QualifiedId(witness.Suite, killed.KillerTest),
            };
        }

        var unknown = missing
            .Concat(
                entries
                    .Where(entry => entry.Verdict is null or MutantVerdict.Unjudged)
                    .Select(entry => entry.Suite)
            )
            .ToArray();
        if (unknown.Length > 0)
        {
            return new MutantVerdict.Unjudged(Cause(entries, unknown));
        }

        var settled = entries.Select(entry => entry.Verdict!).ToArray();
        if (settled.All(verdict => verdict is MutantVerdict.CompileError))
        {
            return settled[0];
        }

        if (settled.All(verdict => verdict is MutantVerdict.Ignored))
        {
            return new MutantVerdict.Ignored();
        }

        var excluded = entries
            .Where(entry => entry.Verdict is MutantVerdict.CompileError or MutantVerdict.Ignored)
            .Select(entry => entry.Suite)
            .ToArray();
        if (excluded.Length > 0)
        {
            return new MutantVerdict.Unjudged(new UnjudgedCause.SuitesIncomplete(excluded));
        }

        if (settled.OfType<MutantVerdict.TimedOut>().FirstOrDefault() is { } exceeded)
        {
            return exceeded;
        }

        return settled.All(verdict => verdict is MutantVerdict.NoCoverage)
            ? new MutantVerdict.NoCoverage()
            : new MutantVerdict.Survived();
    }

    /// <summary>判定を確定できなかった理由。走行の中断を他の理由より優先し、欠けた suite が一つでその理由が分かれば、その理由</summary>
    private static UnjudgedCause Cause(
        (string Suite, MutantVerdict? Verdict)[] entries,
        string[] unknown
    )
    {
        var causes = entries
            .Select(entry => entry.Verdict)
            .OfType<MutantVerdict.Unjudged>()
            .Select(verdict => verdict.Cause)
            .ToArray();
        return (UnjudgedCause?)causes.OfType<UnjudgedCause.Interrupted>().FirstOrDefault()
            ?? causes.OfType<UnjudgedCause.NotRun>().FirstOrDefault()
            ?? (
                unknown.Length == 1 && causes.Length == 1
                    ? causes[0]
                    : new UnjudgedCause.SuitesIncomplete(unknown)
            );
    }

    /// <summary>suite をまたいで同じ変異を見分ける同一性</summary>
    /// <param name="FilePath">変異元ファイルの絶対 path</param>
    /// <param name="Span">変異元のソース上の範囲</param>
    /// <param name="OperatorName">変異を生成した演算子の名前</param>
    /// <param name="Original">変異前のコード断片</param>
    /// <param name="ReferenceKey">文書と正確な単体編集から得た変異の識別子</param>
    /// <param name="Replacement">変異後のコード断片</param>
    private readonly record struct MutantKey(
        string FilePath,
        SourceSpan Span,
        string OperatorName,
        string Original,
        string? ReferenceKey,
        string Replacement
    )
    {
        /// <summary>変異一件の同一性</summary>
        public static MutantKey Of(Mutant mutant) =>
            new(
                mutant.FilePath,
                mutant.Span,
                mutant.OperatorName,
                mutant.Original,
                mutant.ReferenceKey,
                mutant.Replacement
            );
    }

    /// <summary>出力だけでなく compiler の引数を照合する compile の同一性</summary>
    private sealed class CompilationComparer : IEqualityComparer<CscInvocation>
    {
        /// <summary>走行の間で共有する比較</summary>
        public static readonly CompilationComparer Instance = new();

        /// <inheritdoc />
        public bool Equals(CscInvocation? x, CscInvocation? y) =>
            ReferenceEquals(x, y)
            || (
                x is not null
                && y is not null
                && x.ProjectFile == y.ProjectFile
                && x.OutputPath == y.OutputPath
                && x.Arguments.SequenceEqual(y.Arguments, StringComparer.Ordinal)
            );

        /// <inheritdoc />
        public int GetHashCode(CscInvocation obj) =>
            StringComparer.Ordinal.GetHashCode(obj.OutputPath);
    }
}
