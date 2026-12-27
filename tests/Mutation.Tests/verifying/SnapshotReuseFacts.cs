using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>前回判定の継承条件の検査</summary>
public sealed class SnapshotReuseFacts
{
    /// <summary>入力の閉包の同一性、変異列、被覆集合が不変なら判定が継承されること</summary>
    [Test]
    public async Task Unchanged_inputs_inherit_verdicts()
    {
        var mutants = new[]
        {
            ReuseFixture.Mutant(0),
            ReuseFixture.Mutant(1) with
            {
                Replacement = "a * b",
            },
        };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "t1"),
            ReuseFixture.Saved("Survived", null, "a * b")
        );
        var inherited = SnapshotReuse.Inheritable(document, ReuseFixture.Query(mutants));
        await Assert.That(inherited.Count).IsEqualTo(2);
        await Assert
            .That(inherited[new MutantId(0)] is MutantVerdict.Killed { KillerTest: "t1" })
            .IsTrue();
        await Assert.That(inherited[new MutantId(1)] is MutantVerdict.Survived).IsTrue();
    }

    /// <summary>入力の閉包の同一性が前回と違えば、変異列と被覆が前回と同じ変異でも継承されないこと</summary>
    /// <remarks>変異を置いたファイル、テスト assembly、設定、参照する assembly、analyzer と generator、テストの補助 file の変化は、どれも同一性を変える</remarks>
    [Test]
    public async Task A_different_closure_identity_inherits_nothing_even_when_the_mutants_and_coverage_match()
    {
        var mutants = new[] { ReuseFixture.Mutant(0) };
        var document = ReuseFixture.Document(ReuseFixture.Saved("Killed", "t1"));
        var inherited = SnapshotReuse.Inheritable(
            document,
            ReuseFixture.Query(mutants) with
            {
                Identity = ReuseFixture.Identity with { Closure = "another-closure" },
            }
        );
        await Assert.That(inherited.Count).IsEqualTo(0);
    }

    /// <summary>入力の閉包の同一性を示せない側があれば、継承されないこと</summary>
    /// <param name="saved">保存が持つ同一性。前の版が書いた保存や同一性を求めなかった走行の保存は不在</param>
    /// <param name="current">今回の同一性。入力を読めなかったときは不在</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(null, "closure")]
    [Arguments("closure", null)]
    [Arguments(null, null)]
    public async Task An_unknown_closure_identity_on_either_side_inherits_nothing(
        string? saved,
        string? current
    )
    {
        var mutants = new[] { ReuseFixture.Mutant(0) };
        var document = ReuseFixture.Document(ReuseFixture.Saved("Killed", "t1")) with
        {
            ClosureIdentity = saved,
        };
        var inherited = SnapshotReuse.Inheritable(
            document,
            ReuseFixture.Query(mutants) with
            {
                Identity = current is null
                    ? null
                    : ReuseFixture.Identity with
                    {
                        Closure = current,
                    },
            }
        );
        await Assert.That(inherited.Count).IsEqualTo(0);
    }

    /// <summary>被覆するテストの集合が変わった変異は継承されないこと</summary>
    [Test]
    public async Task Changed_covering_test_set_inherits_nothing_for_that_mutant()
    {
        var mutants = new[]
        {
            ReuseFixture.Mutant(0),
            ReuseFixture.Mutant(1) with
            {
                Replacement = "a * b",
            },
        };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "t1"),
            ReuseFixture.Saved("Survived", null, "a * b")
        );
        var coverage = new CoverageMap(
            new Dictionary<MutantId, IReadOnlyList<TestIndex>>
            {
                [new MutantId(0)] = [new TestIndex(0)],
                [new MutantId(1)] = [new TestIndex(0), new TestIndex(1)],
            },
            new HashSet<MutantId>(),
            null
        );
        var inherited = SnapshotReuse.Inheritable(document, ReuseFixture.Query(mutants, coverage));
        await Assert.That(inherited.ContainsKey(new MutantId(0))).IsTrue();
        await Assert.That(inherited.ContainsKey(new MutantId(1))).IsFalse();
    }

    /// <summary>変異列が食い違うファイルは丸ごと継承されないこと</summary>
    [Test]
    public async Task Mismatched_mutant_sequence_inherits_nothing_for_that_file()
    {
        var mutants = new[]
        {
            ReuseFixture.Mutant(0),
            ReuseFixture.Mutant(1) with
            {
                Replacement = "違う置換",
            },
        };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "t1"),
            ReuseFixture.Saved("Survived", null, "a * b")
        );
        var inherited = SnapshotReuse.Inheritable(document, ReuseFixture.Query(mutants));
        await Assert.That(inherited.Count).IsEqualTo(0);
    }

    /// <summary>保存が知らないファイル、変異が減ったファイル、被覆するテストが分からない変異は、継承されないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task What_the_saved_run_cannot_vouch_for_inherits_nothing()
    {
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "t1"),
            ReuseFixture.Saved("Survived", null, "a * b")
        );
        var second = ReuseFixture.Mutant(1) with { Replacement = "a * b" };
        var unknown = document with
        {
            Files = new Dictionary<string, IReadOnlyList<SnapshotMutant>>(StringComparer.Ordinal)
            {
                [ReuseFixture.SourcePath] =
                [
                    ReuseFixture.Saved("Killed", "t1") with
                    {
                        CoveringTests = null,
                    },
                    ReuseFixture.Saved("Survived", null, "a * b"),
                ],
            },
        };

        int[] Inherited(SnapshotDocument saved, params Mutant[] mutants) =>
            [
                .. SnapshotReuse
                    .Inheritable(saved, ReuseFixture.Query(mutants))
                    .Keys.Select(id => id.Value),
            ];

        await Assert
            .That(
                Inherited(
                    document,
                    ReuseFixture.Mutant(0) with
                    {
                        FilePath = ReuseFixture.SourcePath + ".other",
                    },
                    ReuseFixture.Mutant(1) with
                    {
                        Id = new MutantId(1),
                    }
                )
            )
            .IsEmpty();
        await Assert.That(Inherited(document, ReuseFixture.Mutant(0))).IsEmpty();
        await Assert.That(Inherited(unknown, ReuseFixture.Mutant(0), second)).IsEquivalentTo([1]);
    }

    /// <summary>
    /// 単体の source で判定した変異と被覆を観測していない変異は、元のテストの名簿の全件が前回と同じときだけ継承し、
    /// compiler の拒否はテストによらず継承すること
    /// </summary>
    /// <param name="status">保存した判定</param>
    /// <param name="replayed">単体の source で判定する変異か。偽なら、織り込んだが被覆を観測していない変異</param>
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
        var query = new InheritanceQuery("snapshot.json", ReuseFixture.Identity, [mutant], baseline)
        {
            SourceReplayed = replayed ? new HashSet<MutantId> { mutant.Id } : [],
        };

        await Assert
            .That(SnapshotReuse.Inheritable(document, query).ContainsKey(mutant.Id))
            .IsEqualTo(inherits);
    }

    /// <summary>判定の方法が前回と違う変異と、被覆の観測の有無が前回と違う変異は、継承されないこと</summary>
    /// <param name="savedReplayed">前回、単体の source で判定したか</param>
    /// <param name="savedCoverage">前回、被覆を観測したか</param>
    /// <param name="replayed">今回、単体の source で判定するか</param>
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

    /// <summary>単体の source で判定した変異は、テストと参照先の project の入力も前回と一致すると示せるときだけ継承し、織り込んだ変異の継承はそれによらないこと</summary>
    /// <param name="saved">保存が持つ、build し直す全 project の入力の同一性。確かめられなかった保存は不在</param>
    /// <param name="current">今回の同一性。入力を確かめられなければ不在</param>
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
            Identity = ReuseFixture.Identity with { Replay = current },
            SourceReplayed = new HashSet<MutantId> { replayed.Id },
        };

        var inherited = SnapshotReuse.Inheritable(document, query);

        await Assert
            .That(inherited.Keys.Select(id => id.Value))
            .IsEquivalentTo(replayInherits ? [0, 1] : (int[])[0]);
    }

    /// <summary>前回の検出テストの手がかりが、入力の閉包が変わっても同じ演算子、範囲、置換の検出だけから得られること</summary>
    [Test]
    public async Task Prior_killers_come_from_matching_detections_even_after_the_inputs_changed()
    {
        var mutants = new[]
        {
            ReuseFixture.Mutant(0),
            ReuseFixture.Mutant(1) with
            {
                Replacement = "a * b",
            },
            ReuseFixture.Mutant(2) with
            {
                Replacement = "a / b",
            },
        };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "test-1"),
            ReuseFixture.Saved("Survived", null, "a * b")
        );

        var killers = SnapshotReuse.PriorKillers(
            document with
            {
                ClosureIdentity = "another-closure",
            },
            mutants
        );

        await Assert.That(killers.Keys.Select(id => id.Value).ToArray()).IsEquivalentTo([0]);
        await Assert.That(killers[new MutantId(0)]).IsEqualTo("test-1");
    }

    /// <summary>同じファイルで二件以上の保存に当たる変異と、保存が無い場合は手がかりにしないこと</summary>
    [Test]
    public async Task Ambiguous_or_missing_prior_detections_give_no_hint()
    {
        var mutants = new[] { ReuseFixture.Mutant(0) };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "test-0"),
            ReuseFixture.Saved("Killed", "test-1")
        );

        await Assert.That(SnapshotReuse.PriorKillers(document, mutants)).IsEmpty();
        await Assert.That(SnapshotReuse.PriorKillers(null, mutants)).IsEmpty();
    }
}
