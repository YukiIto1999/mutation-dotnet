namespace Mutation.Domain;

/// <summary>集約した判定に添える suite 固有のテストの報告証拠</summary>
internal static class SuiteTestEvidence
{
    /// <summary>観測できた行の和と未取得の suite を持つ行</summary>
    public static DetectionRow Merge(TargetResult[] suites, MutantId?[] ids, string[] missing)
    {
        var planned = new List<TestIndex>();
        var failed = new List<TestIndex>();
        var notRun = new List<TestIndex>();
        var missingSuites = new List<string>(missing);
        var interrupted = new List<InterruptedMatrixRun>();
        var missingFinal = false;
        var start = 0;
        for (var index = 0; index < suites.Length; index++)
        {
            var suite = suites[index];
            if (ids[index] is { } id && suite.Detections.TryGetValue(id, out var row))
            {
                Append(planned, row.Planned, start);
                if (
                    !row.MissingFinal
                    && suite.Verdicts.GetValueOrDefault(id) is MutantVerdict.Killed
                )
                {
                    Append(failed, row.Failed, start);
                }
                else if (!row.MissingFinal && row.Failed.Count > 0)
                {
                    missingSuites.Add(suite.Name);
                }
                Append(notRun, row.NotRun, start);
                missingSuites.AddRange(row.MissingSuites);
                missingFinal |= row.MissingFinal;
                Append(interrupted, row.InterruptedRuns, start);
            }
            else if (
                ids[index] is not { } observed
                || !NoRowRequired(suite.Verdicts.GetValueOrDefault(observed))
            )
            {
                missingSuites.Add(suite.Name);
            }

            start += suite.Tests.Count;
        }

        return new DetectionRow(planned, failed, notRun)
        {
            MissingSuites = missingSuites,
            MissingFinal = missingFinal,
            InterruptedRuns = interrupted,
        };
    }

    private static TestIndex[] Offset(IReadOnlyList<TestIndex> tests, int start) =>
        tests.Select(test => new TestIndex(start + test.Value)).ToArray();

    /// <summary>実行が必要な全変異に欠落のない行が存在するか</summary>
    internal static bool Complete(TargetResult target)
    {
        for (var i = 0; i < target.Mutants.Count; i++)
        {
            var id = target.Mutants[i].Id;
            if (target.Detections.TryGetValue(id, out var row))
            {
                if (!row.IsComplete)
                    return false;
            }
            else if (!NoRowRequired(target.Verdicts.GetValueOrDefault(id)))
                return false;
        }
        return true;
    }

    /// <summary>実行する行を持たない確定状態</summary>
    private static bool NoRowRequired(MutantVerdict? verdict) =>
        verdict is MutantVerdict.NoCoverage or MutantVerdict.Ignored or MutantVerdict.CompileError;

    /// <summary>個別 suite の連番を集約後のテスト連番に移した列の追加</summary>
    private static void Append(
        List<TestIndex> destination,
        IReadOnlyList<TestIndex> source,
        int start
    ) => destination.AddRange(source.Select(test => new TestIndex(start + test.Value)));

    private static void Append(
        List<InterruptedMatrixRun> destination,
        IReadOnlyList<InterruptedMatrixRun> runs,
        int start
    )
    {
        foreach (var run in runs)
            destination.Add(
                new InterruptedMatrixRun(
                    run.RunId,
                    Offset(run.Passed, start),
                    Offset(run.Failed, start)
                )
            );
    }

    /// <summary>名前と識別子を suite で修飾した全テストの通し番号順の列</summary>
    public static List<TestCaseInfo> Tests(TargetResult[] suites)
    {
        var tests = new List<TestCaseInfo>();
        foreach (var suite in suites)
        {
            var start = tests.Count;
            tests.AddRange(
                suite.Tests.Select(
                    (test, offset) =>
                        test with
                        {
                            Index = new TestIndex(start + offset),
                            DisplayName = $"{suite.Name}: {test.DisplayName}",
                            Id = QualifiedId(suite.Name, test.Id ?? test.DisplayName),
                        }
                )
            );
        }

        return tests;
    }

    /// <summary>同じ runner UID を持つ別 suite のテストを区別する報告用 ID</summary>
    public static string QualifiedId(string suite, string uid) =>
        $"{Uri.EscapeDataString(suite)}/{uid}";
}
