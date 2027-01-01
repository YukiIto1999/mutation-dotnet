using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>被覆するテストの実行以外の方法で決まった判定の継承条件の検査</summary>
public sealed class SnapshotReuseJudgingMethodFacts
{
    /// <summary>
    /// 単体の source で判定した変異と被覆を観測していない変異は元のテストの名簿の全件が前回と同じときだけ継承すること
    /// compiler の拒否はテストによらず継承すること
    /// </summary>
    /// <param name="status">保存した判定</param>
    /// <param name="replayed">
    /// 単体の source で判定する変異かどうかを示す真偽値
    /// 偽なら織り込んだが被覆を観測していない変異
    /// </param>
    /// <param name="roster">今回の元のテストの名簿</param>
    /// <param name="inherits">継承するか</param>
    [Test]
    [Arguments("Survived", true, "test-0,test-1", true)]
    [Arguments("Survived", true, "test-0", false)]
    [Arguments("Survived", true, "test-0,test-1,test-2", false)]
    [Arguments("Survived", true, "", false)]
    [Arguments("CompileError", true, "", true)]
    [Arguments("Killed", false, "test-1,test-0", true)]
    [Arguments("Killed", false, "test-0", false)]
    public async Task A_verdict_decided_by_the_whole_suite_needs_the_same_roster(
        string status,
        bool replayed,
        string roster,
        bool inherits
    )
    {
        var mutant = ReuseFixture.Mutant(0);
        var document = ReuseFixture.Document(
            ReuseFixture.Saved(status, status == "Killed" ? "test-1" : null) with
            {
                CoveringTests = null,
                SourceReplayed = replayed,
            }
        ) with
        {
            Tests = [new("test-0", "t0", 1), new("test-1", "t1", 1), new("added", "added", 1)],
            BaselineTests = 2,
        };
        var ids = roster.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var baseline = new BaselineProfile(
            [.. ids.Select((id, index) => new TestCaseInfo(new TestIndex(index), id, 1, id))],
            new TestRoster(ids, [.. ids.Select(_ => 0L)]),
            ReuseFixture.Coverage() with
            {
                UnknownMutants = new HashSet<MutantId> { mutant.Id },
            },
            1
        );
        var query = new InheritanceQuery(
            "snapshot.json",
            Result.Succeeded(ReuseFixture.Identity),
            [mutant],
            baseline
        )
        {
            SourceReplayed = replayed ? new HashSet<MutantId> { mutant.Id } : [],
        };

        await Assert
            .That(SnapshotReuse.Inheritable(document, query).ContainsKey(mutant.Id))
            .IsEqualTo(inherits);
    }

    /// <summary>判定の方法が前回と違う変異と被覆の観測の有無が前回と違う変異は継承されないこと</summary>
    /// <param name="savedReplayed">前回の判定が単体の source によるものかどうかを示す真偽値</param>
    /// <param name="savedCoverage">前回の被覆の観測の有無</param>
    /// <param name="replayed">今回の判定が単体の source によるものかどうかを示す真偽値</param>
    [Test]
    [Arguments(true, false, false)]
    [Arguments(false, true, true)]
    [Arguments(false, false, false)]
    public async Task A_verdict_from_another_method_or_without_observed_coverage_is_not_inherited(
        bool savedReplayed,
        bool savedCoverage,
        bool replayed
    )
    {
        var mutant = ReuseFixture.Mutant(0);
        var saved = ReuseFixture.Saved("Survived", null) with
        {
            SourceReplayed = savedReplayed,
            CoveringTests = savedCoverage ? [0] : null,
        };
        var query = ReuseFixture.Query([mutant]) with
        {
            SourceReplayed = replayed ? new HashSet<MutantId> { mutant.Id } : [],
        };

        await Assert.That(SnapshotReuse.Inheritable(ReuseFixture.Document(saved), query)).IsEmpty();
    }

    /// <summary>単体の source で判定した変異はテストと参照先の project の入力も前回と一致すると示せるときだけ継承し織り込んだ変異の継承はそれによらないこと</summary>
    /// <param name="saved">build し直す全 project の入力について保存が持つ同一性(確かめられなかった保存は不在)</param>
    /// <param name="current">今回の同一性(入力を確かめられなければ不在)</param>
    /// <param name="replayInherits">単体の source で判定した変異を継承するか</param>
    [Test]
    [Arguments("replay", "replay", true)]
    [Arguments("replay", "another-replay", false)]
    [Arguments(null, "replay", false)]
    [Arguments("replay", null, false)]
    [Arguments(null, null, false)]
    public async Task A_replayed_verdict_needs_the_same_inputs_of_every_rebuilt_project(
        string? saved,
        string? current,
        bool replayInherits
    )
    {
        var replayed = ReuseFixture.Mutant(1) with { Replacement = "a * b" };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "t1"),
            ReuseFixture.Saved("CompileError", null, "a * b") with
            {
                CoveringTests = null,
                SourceReplayed = true,
            }
        ) with
        {
            ReplayIdentity = saved,
        };
        var query = ReuseFixture.Query([ReuseFixture.Mutant(0), replayed]) with
        {
            Identity = Result.Succeeded(
                ReuseFixture.Identity with
                {
                    Replay = UnverifiedInputs.Digest(current),
                }
            ),
            SourceReplayed = new HashSet<MutantId> { replayed.Id },
        };

        var inherited = SnapshotReuse.Inheritable(document, query);

        await Assert
            .That(inherited.Keys.Select(id => id.Value))
            .IsEquivalentTo(replayInherits ? [0, 1] : (int[])[0]);
    }
}
