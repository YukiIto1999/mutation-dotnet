using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>状態名の相互変換と probe 上限方針の検査</summary>
public sealed class VerdictVocabularyFacts
{
    /// <summary>全ての確定結果が、名前と説明を経由して同じ結果に戻ること</summary>
    [Test]
    public async Task Every_verdict_roundtrips_through_its_name()
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.Killed("t"),
            new MutantVerdict.Survived(),
            new MutantVerdict.TimedOut(),
            new MutantVerdict.TimedOut("used more than 2048 MiB"),
            new MutantVerdict.NoCoverage(),
            new MutantVerdict.CompileError(),
            new MutantVerdict.CompileError("CS0019"),
            new MutantVerdict.Ignored(),
            new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()),
        ];
        foreach (var verdict in verdicts)
        {
            var restored = VerdictNames.Restore(
                VerdictNames.For(verdict),
                "t",
                detail: VerdictNames.Detail(verdict)
            );
            await Assert.That(restored).IsEqualTo(verdict);
        }
    }

    /// <summary>報告に書く状態名が Stryker の schema の値と一致すること</summary>
    [Test]
    public async Task Verdict_names_follow_the_stryker_schema()
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.Killed("t"),
            new MutantVerdict.Survived(),
            new MutantVerdict.TimedOut(),
            new MutantVerdict.NoCoverage(),
            new MutantVerdict.CompileError(),
            new MutantVerdict.Ignored(),
            new MutantVerdict.Unjudged(new UnjudgedCause.NotRun()),
        ];
        await Assert
            .That(string.Join(' ', verdicts.Select(VerdictNames.For)))
            .IsEqualTo("Killed Survived Timeout NoCoverage CompileError Ignored Pending");
    }

    /// <summary>build しなかった理由ごとに、報告に書く名前が決まること</summary>
    [Test]
    public async Task Unbuilt_reasons_have_their_recorded_names()
    {
        await Assert.That(new UnbuiltReason.NoChangedSource().Name).IsEqualTo("no-changed-source");
        await Assert
            .That(new UnbuiltReason.OutsideMutateScope().Name)
            .IsEqualTo("outside-mutate-scope");
    }

    /// <summary>未知の状態名が Ignored へ縮退すること</summary>
    [Test]
    public async Task Unknown_status_degrades_to_ignored()
    {
        await Assert.That(VerdictNames.Restore("Mystery", null) is MutantVerdict.Ignored).IsTrue();
    }

    /// <summary>検出テスト名のない Killed が目印付きで復元されること</summary>
    [Test]
    public async Task Killed_without_killer_gets_a_placeholder()
    {
        await Assert
            .That(
                VerdictNames.Restore("Killed", null)
                    is MutantVerdict.Killed { KillerTest: "(baseline)" }
            )
            .IsTrue();
    }

    /// <summary>probe 上限がテスト列の最大 probe 数に比例すること</summary>
    [Test]
    public async Task Hit_limit_scales_with_probe_counts()
    {
        var roster = new TestRoster(["a", "b"], [10, 100]);
        await Assert
            .That(HitLimits.For(roster, [new TestIndex(0), new TestIndex(1)]))
            .IsEqualTo((100L * 200) + 100_000);
        await Assert.That(HitLimits.For(roster, [])).IsEqualTo(100_000L);
    }
}
