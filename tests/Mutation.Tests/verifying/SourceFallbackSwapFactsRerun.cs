using Mutation.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>期限を超えた変異は、元の bytes に戻した同じ lane の対照の所要時間から予算を作り直して再実行し、また超えたときだけ期限切れとすること</summary>
    /// <param name="assembly">検査器が書く変異の assembly の中身</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments("hang")]
    [Arguments("slow")]
    public async Task A_timed_out_swap_is_re_run_under_the_budget_the_original_bytes_measured(
        string assembly
    )
    {
        using var stage = new Stage((assembly, null));
        stage.Runs.ControlMs = Runs.SlowMs;

        var result = await stage.CompleteAsync();

        await Assert
            .That(stage.Runs.Seen)
            .IsEquivalentTo([
                Runs.Original,
                (assembly, "original-pdb"),
                Runs.Original,
                (assembly, "original-pdb"),
            ]);
        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(
                assembly == "hang" ? new MutantVerdict.TimedOut() : new MutantVerdict.Killed(TestId)
            );
        await Assert
            .That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.dll")))
            .IsEqualTo("original");
    }

    /// <summary>常駐メモリの上限を超えた変異は、上限を課さない対照の実測から上限を作り直して再実行し、また超えたときだけその上限を添えた検出とすること</summary>
    /// <param name="assembly">検査器が書く変異の assembly の中身</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments("bloat")]
    [Arguments("tight")]
    public async Task A_swap_over_the_memory_limit_is_re_run_under_the_limit_the_original_bytes_measured(
        string assembly
    )
    {
        const long gibibyte = 1L << 30;
        using var stage = new Stage((assembly, null)) { HostPeakBytes = gibibyte };
        stage.Runs.ControlPeakBytes = 2 * gibibyte;

        var result = await stage.CompleteAsync();

        await Assert
            .That(stage.Runs.Seen)
            .IsEquivalentTo([
                Runs.Original,
                (assembly, "original-pdb"),
                Runs.Original,
                (assembly, "original-pdb"),
            ]);
        await Assert
            .That(stage.Runs.MemoryLimits.SequenceEqual([null, 3 * gibibyte, null, 5 * gibibyte]))
            .IsTrue();
        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(
                assembly == "bloat"
                    ? new MutantVerdict.TimedOut(MemoryJudgement.Describe(5 * gibibyte))
                    : new MutantVerdict.Killed(TestId)
            );
    }

    /// <summary>期限を超えた変異の対照が今の機での所要時間を与えなければ、再実行せず、対照の結末に応じた未判定にすること</summary>
    /// <param name="control">対照の結末</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments(nameof(NativeTestCompletion.TimedOut))]
    [Arguments(nameof(NativeTestCompletion.Cancelled))]
    [Arguments(nameof(NativeTestCompletion.TestsFailed))]
    [Arguments(nameof(NativeTestCompletion.Abnormal))]
    [Arguments(Runs.OtherRoster)]
    public async Task A_timed_out_swap_without_a_passing_control_is_unjudged(string control)
    {
        using var stage = new Stage(("hang", null));
        stage.Runs.Control = control;

        var result = await stage.CompleteAsync();

        await Assert
            .That(stage.Runs.Seen)
            .IsEquivalentTo([Runs.Original, ("hang", "original-pdb"), Runs.Original]);
        var cause = result.Verdicts[new MutantId(1)] is MutantVerdict.Unjudged unjudged
            ? unjudged.Cause
            : null;
        await Assert.That(cause).IsNotNull();
        await Assert
            .That(cause!.GetType().Name)
            .IsEqualTo(
                control switch
                {
                    nameof(NativeTestCompletion.TimedOut) => nameof(UnjudgedCause.ContendedTimeout),
                    nameof(NativeTestCompletion.Cancelled) => nameof(UnjudgedCause.Interrupted),
                    _ => nameof(UnjudgedCause.RunnerFailure),
                }
            );
    }
}
