using System.Text.Json;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>報告の変異ごとの proof の検査</summary>
public sealed class StrykerReportProofFacts
{
    /// <summary>判定を確かめた方法と経路が判定と最初の実行の記録から決まること</summary>
    /// <remarks>
    /// 隔離の記録を持たない実行は strict では証明付き共有実行で review では事前状態を確かめない共有 worker
    /// 継承した変異は判定の種類によらず継承
    /// 実行の記録の無い未被覆は対照で決まった判定
    /// 判定し直しの後の記録による方法の変更は無し
    /// </remarks>
    /// <param name="policy">走行の判定方針</param>
    /// <param name="shared">隔離でない実行で判定した変異の proof</param>
    /// <returns>書き出しと読み戻しまで含む非同期検査</returns>
    [Test]
    [Arguments("strict", "walk")]
    [Arguments("strict+recheck", "walk")]
    [Arguments("review", "shared")]
    public async Task Each_mutant_names_how_its_verdict_was_established(
        string policy,
        string shared
    )
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.Killed("Calc.Add"),
            new MutantVerdict.Survived(),
            new MutantVerdict.Killed("Calc.Sub"),
            new MutantVerdict.NoCoverage(),
            new MutantVerdict.CompileError(),
            new MutantVerdict.Survived(),
        ];
        MutantTiming[] timings =
        [
            new(new MutantId(0), 10, 1),
            new(new MutantId(1), 20, 3, Isolated: true),
            new(new MutantId(0), 30, 3, Isolated: true),
            new(new MutantId(5), 40, 3, Isolated: true),
        ];

        var mutants = Written(
            verdicts,
            timings,
            policy,
            sourceMutant: new MutantId(5),
            inherited: new MutantId(2)
        );

        await Assert
            .That(string.Join(',', mutants.Select(m => m.GetProperty("proof").GetString())))
            .IsEqualTo($"{shared},isolated,inherited,coverage,compiler,source");
        await Assert
            .That(string.Join(',', mutants.Select(m => m.GetProperty("engine").GetString())))
            .IsEqualTo("schemata,schemata,schemata,schemata,schemata,source");
    }

    /// <summary>
    /// build が拒否した変異の理由に拒否した診断が残り常駐メモリの上限を超えた変異の理由にその上限が残ること
    /// 説明の無い判定では理由を書かないこと
    /// </summary>
    /// <returns>書き出しと読み戻しまで含む非同期検査</returns>
    [Test]
    public async Task A_verdict_with_an_explanation_carries_it_as_the_status_reason()
    {
        MutantVerdict[] verdicts =
        [
            new MutantVerdict.CompileError("A.cs(3,5): error CS0162: Unreachable code detected"),
            new MutantVerdict.CompileError(),
            new MutantVerdict.TimedOut("the test process used more than 2048 MiB of memory"),
            new MutantVerdict.TimedOut(),
        ];

        var mutants = Written(verdicts, [], "strict", sourceMutant: new MutantId(0));

        await Assert
            .That(mutants[0].GetProperty("statusReason").GetString())
            .IsEqualTo("Rejected by the build: A.cs(3,5): error CS0162: Unreachable code detected");
        await Assert.That(mutants[1].TryGetProperty("statusReason", out _)).IsFalse();
        await Assert
            .That(mutants[2].GetProperty("statusReason").GetString())
            .Contains("the test process used more than 2048 MiB of memory");
        await Assert.That(mutants[3].TryGetProperty("statusReason", out _)).IsFalse();
    }

    /// <summary>指定の判定と実行の記録を持つ対象一件の報告から変異を連番順に並べた列</summary>
    /// <param name="verdicts">連番順の判定</param>
    /// <param name="timings">変異ごとの実行の記録</param>
    /// <param name="policy">走行の判定方針</param>
    /// <param name="sourceMutant">単体ソースで検査した変異</param>
    /// <param name="inherited">前回の保存から継承した変異</param>
    /// <returns>書き出した報告の変異の列</returns>
    private static JsonElement[] Written(
        MutantVerdict[] verdicts,
        MutantTiming[] timings,
        string policy,
        MutantId sourceMutant,
        params MutantId[] inherited
    ) =>
        WrittenReports.Mutants(
            WrittenReports.Target("T", verdicts) with
            {
                MutantTimings = timings,
                SourceMutantIds = new HashSet<MutantId> { sourceMutant },
                InheritedMutantIds = inherited.ToHashSet(),
            },
            policy
        );
}
