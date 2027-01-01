using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>前回の保存から得る検出テストの手がかりの検査</summary>
public sealed class SnapshotReusePriorKillerFacts
{
    /// <summary>入力の閉包が変わっても前回の検出テストの手がかりが演算子・範囲・置換が同じ検出だけから得られること</summary>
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

    /// <summary>同じファイルで二件以上の保存に当たる変異は手がかりにせず保存が無い場合も手がかりにしないこと</summary>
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
