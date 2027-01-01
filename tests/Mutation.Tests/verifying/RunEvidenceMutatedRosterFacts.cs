using Mutation.Domain;
using Mutation.Protocol;
using TUnit.Core;
using static Mutation.Tests.RunEvidenceInputs;

namespace Mutation.Tests;

/// <summary>変異の下で名簿が変わった run を変異後の名簿の観測で裏付ける判定の検査</summary>
public sealed class RunEvidenceMutatedRosterFacts
{
    /// <summary>変異で名簿が空になれば失敗がなくても生存の証拠にならないこと</summary>
    [Test]
    public async Task A_mutant_that_empties_the_roster_has_no_witness_for_survival()
    {
        var completed = Completed(WorkerContract.OutcomeSurvived, [], []) with
        {
            MutatedRoster = [],
        };

        var verdict = Judge(completed, Expect());

        var detail = verdict
            is MutantVerdict.Unjudged { Cause: UnjudgedCause.RunnerFailure failure }
            ? failure.Detail
            : "";
        await Assert.That(detail).Contains("no test was requested");
    }

    /// <summary>変異の下で名簿が変わった run は変異後の名簿の観測で判定し名簿の変化そのものを検出に数えないこと</summary>
    /// <remarks>
    /// data source の列挙を通る変異が b を b' に変えた run
    /// 無変異の名簿で完了を求めると生存も検出も未判定になっていた状況
    /// </remarks>
    /// <param name="failed">変異後の名簿で失敗したテストの `,` 区切り(無ければ空)</param>
    /// <param name="completed">変異後の名簿で完了したテストの `,` 区切り</param>
    /// <param name="expected">
    /// 判定の記述
    /// Killed:{検出テスト}・Survived・Unjudged のどれか
    /// </param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("", "a,b'", "Survived")]
    [Arguments("b'", "a,b'", "Killed:b")]
    [Arguments("a", "a,b'", "Killed:a")]
    [Arguments("", "a", "Unjudged")]
    public async Task A_run_whose_roster_the_mutant_changed_is_judged_on_the_mutated_roster(
        string failed,
        string completed,
        string expected
    )
    {
        string[] failures = failed.Length == 0 ? [] : failed.Split(',');
        var outcome =
            failures.Length > 0 ? WorkerContract.OutcomeKilled : WorkerContract.OutcomeSurvived;
        var response = Completed(outcome, failures, completed.Split(',')) with
        {
            MutatedRoster = ["a", "b'"],
        };

        var verdict = Judge(response, Expect());

        await Assert.That(Describe(verdict)).IsEqualTo(expected);
    }

    /// <summary>変異が幾つものテストを別の識別子に変えたときの検出は要求した順で最初に消えたテストで記すこと</summary>
    [Test]
    public async Task A_failure_after_several_tests_vanished_names_the_first_requested_one()
    {
        var response = Completed(WorkerContract.OutcomeKilled, ["b'"], ["a'", "b'"]) with
        {
            MutatedRoster = ["a'", "b'"],
        };

        var verdict = Judge(response, Expect());

        await Assert.That(verdict).IsEqualTo(new MutantVerdict.Killed("a"));
    }

    /// <summary>テストが増えただけの名簿で増えたテストが失敗したときの検出は要求した名簿に無いそのテストの識別子と表示名で記すこと</summary>
    [Test]
    public async Task A_failure_of_a_test_the_mutant_added_names_that_test()
    {
        var response = Completed(WorkerContract.OutcomeKilled, ["c"], ["a", "b", "c"]) with
        {
            MutatedRoster = ["a", "b", "c"],
            KillerTest = "Calc.Added",
        };

        var verdict = Judge(response, Expect() with { AllFailures = true });

        await Assert
            .That(verdict)
            .IsEqualTo(new MutantVerdict.Killed("c") { KillerName = "Calc.Added" });
    }

    /// <summary>判定の比較用の記述</summary>
    private static string Describe(MutantVerdict verdict) =>
        verdict switch
        {
            MutantVerdict.Killed killed => $"Killed:{killed.KillerTest}",
            MutantVerdict.Survived => "Survived",
            MutantVerdict.Unjudged => "Unjudged",
            _ => verdict.ToString(),
        };
}
