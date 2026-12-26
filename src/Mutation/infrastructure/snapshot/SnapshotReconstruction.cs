using Mutation.Domain;


namespace Mutation.Infrastructure.Snapshot;

/// <summary>生成入力が完全一致したときの、前回実行からの結果の再構築</summary>
public static class SnapshotReconstruction
{
    /// <summary>保存が今回の入力と完全一致し、そのまま再利用できるか</summary>
    /// <param name="document">前回の保存</param>
    /// <param name="fingerprint">今回の生成入力の指紋</param>
    /// <param name="testAssemblyPath">今回のテスト assembly の絶対 path</param>
    /// <returns>全段階を省けるなら真</returns>
    public static bool IsFullMatch(SnapshotDocument? document, string? fingerprint, string testAssemblyPath) =>
        document?.CompilationFingerprint is { } saved
        && saved == fingerprint
        && document.TestAssemblyHash == SnapshotStore.HashOf(testAssemblyPath);

    /// <summary>保存からの対象の確定結果の再構築</summary>
    /// <param name="document">完全一致した前回の保存</param>
    /// <param name="targetName">対象 project の名前</param>
    /// <returns>前回と同じ判定を持つ確定結果</returns>
    public static TargetResult Rebuild(SnapshotDocument document, string targetName)
    {
        var mutants = new List<Mutant>();
        var verdicts = new Dictionary<MutantId, MutantVerdict>();
        var covering = new Dictionary<MutantId, IReadOnlyList<TestIndex>>();
        var replayed = new HashSet<MutantId>();
        HashSet<MutantId>? unknown = null;
        var testCount = document.Tests.Count;
        var nextId = 0;
        foreach (var (path, file) in document.Files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            foreach (var saved in file.Mutants)
            {
                var id = new MutantId(nextId++);
                mutants.Add(
                    new Mutant(
                        id,
                        saved.Operator,
                        path,
                        new SourceSpan(saved.Line, saved.Column, saved.EndLine, saved.EndColumn),
                        saved.Original,
                        saved.Replacement,
                        saved.InStaticContext
                    ) { ReferenceKey = saved.ReferenceKey }
                );
                verdicts[id] = VerdictNames.Restore(saved.Status, saved.KilledBy, saved.KillerName, saved.Detail);
                if (saved.SourceReplayed)
                {
                    replayed.Add(id);
                }

                if (CoveringIndexes(saved, testCount) is { } indexes)
                {
                    if (indexes.Length > 0)
                    {
                        covering[id] = indexes;
                    }
                }
                else
                {
                    (unknown ??= []).Add(id);
                }
            }
        }

        var tests = document.Tests
            .Select((t, index) => new TestCaseInfo(new TestIndex(index), t.Name, t.Ms, t.Passed, t.Id))
            .ToArray();
        var coverage = new CoverageMap(covering, new HashSet<MutantId>(), null) { UnknownMutants = unknown };
        return new TargetResult(
            targetName, mutants, verdicts, tests, TargetTimings.None, [], 0, new Dictionary<MutantId, DetectionRow>()
        )
        {
            Coverage = coverage,
            SourceMutantIds = replayed,
            InheritedMutantIds = verdicts
                .Where(pair => pair.Value is MutantVerdict.Killed or MutantVerdict.Survived or MutantVerdict.TimedOut or MutantVerdict.CompileError)
                .Select(pair => pair.Key)
                .ToHashSet(),
        };
    }

    /// <summary>保存時の名簿を参照する被覆テスト連番の復元</summary>
    /// <param name="saved">保存した変異の被覆観測</param>
    /// <param name="testCount">復元する名簿の件数</param>
    /// <returns>
    /// 観測したテスト連番
    /// 観測か参照先がなければ不在
    /// </returns>
    private static TestIndex[]? CoveringIndexes(SnapshotMutant saved, int testCount)
    {
        if (saved.CoveringTests is not { } indexes)
        {
            return null;
        }

        if (indexes.Count == 0)
        {
            return [];
        }

        var restored = new TestIndex[indexes.Count];
        for (var i = 0; i < restored.Length; i++)
        {
            var index = indexes[i];
            if ((uint)index >= (uint)testCount)
            {
                return null;
            }
            restored[i] = new TestIndex(index);
        }

        return restored;
    }
}
