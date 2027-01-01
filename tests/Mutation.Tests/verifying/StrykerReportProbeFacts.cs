using System.Text.Json;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>compile の検査器が判定できなかった単体ソースの候補を報告にどう記述するかの検査</summary>
public sealed class StrykerReportProbeFacts
{
    /// <summary>検査器が判定できなかった理由が SDK の build による判定にも未判定の理由にも残ること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_probe_unavailable_reason_survives_in_the_status_reason()
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.Survived(),
            new MutantVerdict.Unjudged(new UnjudgedCause.RunnerFailure("baseline-abnormal")),
            new MutantVerdict.Survived(),
        ];
        var unavailable = new Dictionary<MutantId, string>
        {
            [new MutantId(0)] = "compiler の検査器: 開けない",
            [new MutantId(1)] = "compiler の検査器: 開けない",
        };

        var target = WrittenReports.Target("T", verdicts);
        var mutants = WrittenReports.Mutants(
            target with
            {
                SourceMutantIds = target.Verdicts.Keys.ToHashSet(),
                ProbeUnavailable = unavailable,
            }
        );

        await Assert
            .That(mutants[0].GetProperty("statusReason").GetString())
            .IsEqualTo(
                "Compiler probe unavailable, judged by the SDK build (compiler の検査器: 開けない)"
            );
        await Assert
            .That(mutants[1].GetProperty("statusReason").GetString()!)
            .EndsWith("; compiler probe unavailable (compiler の検査器: 開けない)");
        await Assert.That(mutants[2].TryGetProperty("statusReason", out _)).IsFalse();
    }
}
