namespace Mutation.Domain;

/// <summary>同じ対象の compile を複数のテスト suite で検査した結果を suite をまたいで一つの結果に束ねる処理</summary>
/// <remarks>
/// suite をまたいで同じ変異は suite ごとの判定の平均や件数の和にせず一つの欠陥として集計
/// 変異の同一性は suite ごとの連番に頼らず file・範囲・演算子・元と置換の断片で決定
/// どれかの suite が検出すればその suite と検出したテストを証拠に検出
/// 生存とするのは組の全 suite がその変異の判定を確定しどれも検出しなかったときだけ
/// 被覆なしとするのは全 suite が被覆なしのときだけ
/// 判定に至らなかった suite が残りどの suite も検出していなければ判定を確定できなかったものとして残しどの suite が欠けたかを明示
/// 対象の compile が違う suite は同じ変異を検査していないので束ねの対象外
/// compile が分からない失敗した suite は組の全ての束ねで欠けた suite として集計
/// </remarks>
public static class SuiteAggregation
{
    /// <summary>走行の帰結を suite の組ごとに束ねた帰結に置き換える処理</summary>
    /// <remarks>
    /// 組に入らない対象の帰結はそのまま保持
    /// 束ねた帰結は組の先頭の位置に置き判定に至らなかった suite の帰結はその後ろに保持
    /// </remarks>
    /// <param name="result">対象ごとの帰結を持つ確定結果(帰結は走行の対象の列と同じ順)</param>
    /// <param name="groups">束ねる対象の組</param>
    /// <returns>組ごとに束ねた確定結果(組がなければ元の結果)</returns>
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

    /// <summary>組一つの帰結を対象の compile ごとに束ねた結果と判定に至らなかった suite の帰結に置き換える処理</summary>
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

    /// <summary>同じ compile の帰結の集約か単独の帰結の保持</summary>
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

    /// <summary>同じ対象の compile を検査した suite の結果を変異ごとに suite をまたいだ判定を持つ一つの結果に束ねる処理</summary>
    private static TargetResult Combined(
        string name,
        TargetResult[] suites,
        string[] missing,
        bool detectionMatrix
    )
    {
        var (positions, mutants) = SuiteMutantIdentity.UniqueMutants(suites);
        var bySuite = suites.Select(SuiteMutantIdentity.MutantIds).ToArray();
        var verdicts = new Dictionary<MutantId, MutantVerdict>(mutants.Count);
        var rows = new Dictionary<MutantId, DetectionRow>();
        foreach (var (key, position) in positions)
        {
            var id = mutants[position].Id;
            var ids = bySuite.Select(map => map.GetValueOrDefault(key)).ToArray();
            verdicts.Add(id, CrossSuiteVerdict.Decide(Entries(suites, ids), missing));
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

    /// <summary>
    /// 一意の変異一件に対する suite の名前とその suite の判定の組
    /// suite がこの変異を一意に生成していなければ判定は不在
    /// </summary>
    /// <param name="suites">同じ compile を検査した suite の結果</param>
    /// <param name="ids">suite ごとに見たこの変異の suite 内の連番</param>
    /// <returns>suite の順の組</returns>
    private static (string Suite, MutantVerdict? Verdict)[] Entries(
        TargetResult[] suites,
        MutantId?[] ids
    ) =>
        [
            .. suites.Select(
                (suite, i) =>
                    (
                        suite.Name,
                        ids[i] is { } found ? suite.Verdicts.GetValueOrDefault(found) : null
                    )
            ),
        ];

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
