using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>前回判定の継承条件の検査</summary>
public sealed class SnapshotReuseFacts
{
    /// <summary>入力の閉包の同一性・変異列・被覆集合が不変なら判定が継承されること</summary>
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

    /// <summary>入力の閉包の同一性が前回と違えば変異列と被覆が前回と同じ変異でも継承されないこと</summary>
    /// <remarks>変異を置いたファイル・テスト assembly・設定・参照する assembly・analyzer と generator・テストの補助 file のどれが変わっても同一性は変化</remarks>
    [Test]
    public async Task A_different_closure_identity_inherits_nothing_even_when_the_mutants_and_coverage_match()
    {
        var mutants = new[] { ReuseFixture.Mutant(0) };
        var document = ReuseFixture.Document(ReuseFixture.Saved("Killed", "t1"));
        var inherited = SnapshotReuse.Inheritable(
            document,
            ReuseFixture.Query(mutants) with
            {
                Identity = Result.Succeeded(
                    ReuseFixture.Identity with
                    {
                        Closure = "another-closure",
                    }
                ),
            }
        );
        await Assert.That(inherited.Count).IsEqualTo(0);
    }

    /// <summary>入力の閉包の同一性を示せない側があれば継承されないこと</summary>
    /// <param name="saved">
    /// 保存が持つ同一性
    /// 前の版が書いた保存や同一性を求めなかった走行の保存では同一性は不在
    /// </param>
    /// <param name="current">今回の同一性(入力を読めなかったときは不在)</param>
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
                    ? UnverifiedInputs.Identity
                    : Result.Succeeded(ReuseFixture.Identity with { Closure = current }),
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

    /// <summary>演算子・位置・置換のどれか一つだけでも前回と違う変異があるファイルは丸ごと継承されないこと</summary>
    /// <param name="changed">二件目の変異で前回と変えるもの</param>
    [Test]
    [Arguments("operator")]
    [Arguments("span")]
    [Arguments("replacement")]
    public async Task Mismatched_mutant_sequence_inherits_nothing_for_that_file(string changed)
    {
        var second = ReuseFixture.Mutant(1) with { Replacement = "a * b" };
        second = changed switch
        {
            "operator" => second with { OperatorName = "another-op" },
            "span" => second with { Span = new SourceSpan(2, 1, 2, 5) },
            _ => second with { Replacement = "違う置換" },
        };
        var document = ReuseFixture.Document(
            ReuseFixture.Saved("Killed", "t1"),
            ReuseFixture.Saved("Survived", null, "a * b")
        );
        var inherited = SnapshotReuse.Inheritable(
            document,
            ReuseFixture.Query([ReuseFixture.Mutant(0), second])
        );
        await Assert.That(inherited.Count).IsEqualTo(0);
    }

    /// <summary>保存が知らないファイル・変異が減ったファイル・被覆するテストが分からない変異は継承されないこと</summary>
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
}
