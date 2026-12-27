using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変異の実行に許す常駐メモリの上限と、対照から決め直した資源の検査</summary>
public sealed class MemoryJudgementFacts
{
    private const long Gibibyte = 1L << 30;

    /// <summary>上限は変異のない実行の最大の二倍に余裕を足し、実測がなければ課さないこと</summary>
    [Test]
    public async Task The_limit_leaves_room_above_twice_the_baseline_and_needs_a_measurement()
    {
        await Assert.That(MemoryJudgement.Limit(0)).IsEqualTo(Gibibyte);
        await Assert.That(MemoryJudgement.Limit(3 * Gibibyte)).IsEqualTo(7 * Gibibyte);
        await Assert.That(MemoryJudgement.Limit(null)).IsNull();
    }

    /// <summary>決め直した上限は、対照の最大に従って広がり、最初の上限より縮まず、課していなかった上限を作らないこと</summary>
    [Test]
    public async Task The_remeasured_limit_follows_a_larger_control_and_never_shrinks()
    {
        await Assert
            .That(MemoryJudgement.Relimit(3 * Gibibyte, 4 * Gibibyte))
            .IsEqualTo(9 * Gibibyte);
        await Assert.That(MemoryJudgement.Relimit(3 * Gibibyte, 0)).IsEqualTo(3 * Gibibyte);
        await Assert.That(MemoryJudgement.Relimit(3 * Gibibyte, null)).IsEqualTo(3 * Gibibyte);
        await Assert.That(MemoryJudgement.Relimit(null, 4 * Gibibyte)).IsNull();
    }

    /// <summary>二つの実測の大きい方を採り、測れなかった側を 0 と見なさないこと</summary>
    [Test]
    public async Task The_peak_of_two_measurements_ignores_the_missing_one()
    {
        await Assert.That(MemoryJudgement.Peak(5, 7)).IsEqualTo(7);
        await Assert.That(MemoryJudgement.Peak(7, 5)).IsEqualTo(7);
        await Assert.That(MemoryJudgement.Peak(7, null)).IsEqualTo(7);
        await Assert.That(MemoryJudgement.Peak(null, 7)).IsEqualTo(7);
        await Assert.That(MemoryJudgement.Peak(null, null)).IsNull();
    }

    /// <summary>報告に載る記述が、超えた上限を MiB で示すこと</summary>
    [Test]
    public async Task The_description_names_the_limit_in_mebibytes() =>
        await Assert
            .That(MemoryJudgement.Describe(2 * Gibibyte))
            .IsEqualTo("the test process used more than 2048 MiB of memory");

    /// <summary>対照から決め直した資源が、時間と常駐メモリのどちらも対照に従うこと</summary>
    [Test]
    public async Task A_remeasured_allowance_follows_the_control_in_both_time_and_memory()
    {
        var first = new RunAllowance(1_000, 3 * Gibibyte);

        await Assert
            .That(first.Remeasured(50_000, 4 * Gibibyte))
            .IsEqualTo(new RunAllowance(MutantScheduler.TimeBudget(50_000), 9 * Gibibyte));
        await Assert
            .That(new RunAllowance(1_000, null).Remeasured(50_000, 4 * Gibibyte).MemoryBytes)
            .IsNull();
    }
}
