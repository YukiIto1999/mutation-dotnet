using System.Diagnostics.CodeAnalysis;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>前回実行からの結果の再構築(生成入力が完全一致した場合)</summary>
public static class SnapshotReconstruction
{
    /// <summary>保存が今回の入力と完全一致してそのまま再利用できるかの判定</summary>
    /// <remarks>単体の source で判定した変異はテストと参照先の project を build し直した結果なのでそれらの入力の一致も必要条件</remarks>
    /// <param name="document">前回の保存</param>
    /// <param name="identity">
    /// 今回の再利用の同一性
    /// 確かめられない入力があれば一致を示すことは不可能
    /// </param>
    /// <returns>全段階を省けるなら真</returns>
    public static bool IsFullMatch(
        [NotNullWhen(true)] SnapshotDocument? document,
        Result<ReuseIdentity, UnverifiedInput> identity
    ) =>
        document?.CompilationFingerprint is { } saved
        && !identity.IsFailed(out _, out var current)
        && saved == current.Fingerprint
        && (
            SnapshotReuse.ReplayGapOf(document, current) is null
            || !document.Files.Values.Any(mutants => mutants.Any(mutant => mutant.SourceReplayed))
        );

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
        foreach (
            var (path, savedMutants) in document.Files.OrderBy(
                pair => pair.Key,
                StringComparer.Ordinal
            )
        )
        {
            foreach (var saved in savedMutants)
            {
                var id = new MutantId(nextId++);
                mutants.Add(Restore(id, path, saved));
                verdicts[id] = VerdictNames.Restore(
                    saved.Status,
                    saved.KilledBy,
                    saved.KillerName,
                    saved.Detail
                );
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

        var coverage = new CoverageMap(covering, new HashSet<MutantId>(), null)
        {
            UnknownMutants = unknown,
        };
        return Confirmed(targetName, document, mutants, verdicts, coverage, replayed);
    }

    /// <summary>復元した変異と判定と被覆から得た確定結果(時間と検出の記録なし)</summary>
    /// <param name="targetName">対象 project の名前</param>
    /// <param name="document">完全一致した前回の保存</param>
    /// <param name="mutants">復元した変異</param>
    /// <param name="verdicts">復元した判定</param>
    /// <param name="coverage">復元した被覆</param>
    /// <param name="replayed">単体の source で判定した変異</param>
    /// <returns>前回と同じ判定を持つ確定結果</returns>
    private static TargetResult Confirmed(
        string targetName,
        SnapshotDocument document,
        List<Mutant> mutants,
        Dictionary<MutantId, MutantVerdict> verdicts,
        CoverageMap coverage,
        HashSet<MutantId> replayed
    )
    {
        var tests = document
            .Tests.Select((t, index) => new TestCaseInfo(new TestIndex(index), t.Name, t.Ms, t.Id))
            .ToArray();
        return new TargetResult(
            targetName,
            mutants,
            verdicts,
            tests,
            TargetTimings.None,
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        )
        {
            Coverage = coverage,
            SourceMutantIds = replayed,
            InheritedMutantIds = Inherited(verdicts),
        };
    }

    /// <summary>保存した変異に今回の連番を振って行う復元</summary>
    /// <param name="id">今回の実行で振る連番</param>
    /// <param name="path">変異のある source の path</param>
    /// <param name="saved">保存した変異</param>
    /// <returns>保存時と同じ位置と置換を持つ変異</returns>
    private static Mutant Restore(MutantId id, string path, SnapshotMutant saved) =>
        new(
            id,
            saved.Operator,
            path,
            new SourceSpan(saved.Line, saved.Column, saved.EndLine, saved.EndColumn),
            saved.Original,
            saved.Replacement,
            saved.InStaticContext
        )
        {
            ReferenceKey = saved.ReferenceKey,
        };

    /// <summary>確定した判定を持つ変異(前回の判定を引き継いだと示す対象)</summary>
    /// <param name="verdicts">復元した判定</param>
    /// <returns>殺害・生存・時間切れ・compile 失敗のいずれかと判定した変異の連番</returns>
    private static HashSet<MutantId> Inherited(Dictionary<MutantId, MutantVerdict> verdicts) =>
        verdicts
            .Where(pair =>
                pair.Value
                    is MutantVerdict.Killed
                        or MutantVerdict.Survived
                        or MutantVerdict.TimedOut
                        or MutantVerdict.CompileError
            )
            .Select(pair => pair.Key)
            .ToHashSet();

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
