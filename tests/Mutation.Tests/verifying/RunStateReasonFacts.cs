using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>判定に至らなかった対象と変異の理由が報告を読む人に届く形の検査</summary>
public sealed class RunStateReasonFacts
{
    /// <summary>判定に至らなかった対象の理由が種類の名前と人が次に見るべき値を持つこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_failed_target_names_the_kind_of_failure_and_what_to_look_at()
    {
        PipelineFailure[] failures =
        [
            new PipelineFailure.TargetFrameworkUnresolved(
                "/repo/T.csproj",
                null,
                ["net8.0", "net10.0"]
            ),
            new PipelineFailure.TargetFrameworkUnresolved("/repo/T.csproj", "net9.0", []),
            new PipelineFailure.UnjudgedOnChangedLines(3, []),
            new PipelineFailure.CompileFailed("  \n"),
        ];

        var reasons = WrittenReports
            .Of(
                new MutationRunResult(
                    [
                        .. failures.Select(
                            (failure, index) => new TargetOutcome.Failed($"T{index}", failure, 0)
                        ),
                    ],
                    new PhaseTimings(0, 0, 0, 0, 0, 0)
                )
            )["mutation-report.json"]
            .GetProperty("run")
            .GetProperty("failureReasons");

        await Assert
            .That(reasons.EnumerateObject().Select(reason => reason.Value.GetString()!))
            .IsEquivalentTo([
                "TargetFrameworkUnresolved: /repo/T.csproj (requested: none; available: net8.0, net10.0)",
                "TargetFrameworkUnresolved: /repo/T.csproj (requested: net9.0; available: )",
                "UnjudgedOnChangedLines: 3 mutants",
                "CompileFailed",
            ]);
    }

    /// <summary>未判定の変異の理由が判定しなかった suite と互いに食い違った二つの判定を名指しすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_unjudged_mutant_names_the_missing_suites_and_the_conflicting_verdicts()
    {
        var mutants = WrittenReports.Mutants(
            WrittenReports.Target(
                "T",
                new MutantVerdict.Unjudged(
                    new UnjudgedCause.SuitesIncomplete(["Unit", "Integration"])
                ),
                new MutantVerdict.Unjudged(new UnjudgedCause.Unstable("Killed", "Survived"))
            )
        );

        await Assert
            .That(mutants.Select(mutant => mutant.GetProperty("statusReason").GetString()!))
            .IsEquivalentTo([
                "Unjudged: no test suite detected this mutant and these suites did not judge it: Unit, Integration",
                "Unjudged: the verdict was not reproducible; it was Killed, then Survived when rechecked in a fresh process with the roster reversed",
            ]);
    }

    /// <summary>runner の失敗の理由は変異ごとには最初の一行を 200 文字まで残して途中で切ったときだけ省略の印を付けること</summary>
    /// <param name="length">理由の一行目の長さ</param>
    /// <param name="kept">残す文字数</param>
    /// <param name="mark">一行目の後に続く印</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(200, 200, "")]
    [Arguments(201, 200, "...")]
    public async Task A_long_runner_failure_is_cut_to_its_first_line(
        int length,
        int kept,
        string mark
    )
    {
        var detail = new string('x', length) + "\r\n   at Host.Open()";

        var reason = WrittenReports
            .Mutants(
                WrittenReports.Target(
                    "T",
                    new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure(detail))
                )
            )[0]
            .GetProperty("statusReason")
            .GetString()!;

        await Assert.That(reason).EndsWith($" ({new string('x', kept)}{mark})");
    }
}
