namespace Mutation.Domain;

/// <summary>同じ変異への suite ごとの判定から決まる suite をまたいだ一つの判定の規則</summary>
internal static class CrossSuiteVerdict
{
    /// <summary>suite ごとの判定から決まる suite をまたいだ一つの判定</summary>
    /// <param name="entries">
    /// suite の名前とその suite の判定
    /// その suite がこの変異を生成していなければ不在
    /// </param>
    /// <param name="missing">判定に至らなかった suite の名前</param>
    internal static MutantVerdict Decide(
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

    /// <summary>
    /// 判定を確定できなかった理由
    /// 走行の中断を他の理由より優先
    /// 欠けた suite が一つでその理由が分かればその理由
    /// </summary>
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
}
