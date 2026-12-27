using System.Text.Json;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>一回の走行が残す報告の組と、対象をまたぐ集計の検査</summary>
public sealed class ReportBundleFacts
{
    /// <summary>束ねた対象があれば、束ねる前の判定と実測が suite ごとに別の報告に残り、束ねていない対象もそこに並ぶこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_merged_target_is_also_reported_suite_by_suite()
    {
        var reports = WrittenReports.Of(
            WrittenReports.Run(
                Merged(),
                WrittenReports.Target("Alone", new MutantVerdict.Survived())
            )
        );

        await Assert.That(Names(reports["timings.json"])).IsEqualTo("Merged,Alone");
        await Assert.That(Names(reports["suite-timings.json"])).IsEqualTo("Unit,Integration,Alone");
        await Assert
            .That(
                string.Join(
                    ',',
                    reports["suite-mutation-report.json"]
                        .GetProperty("testFiles")
                        .EnumerateObject()
                        .Select(tests => tests.Name)
                )
            )
            .IsEqualTo("Unit,Integration,Alone");
    }

    /// <summary>束ねた対象の無い走行が、前の走行の suite ごとの報告を残さないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_run_without_suites_removes_the_suite_reports_of_the_previous_run()
    {
        var reports = WrittenReports.Of(
            WrittenReports.Run(Merged()),
            WrittenReports.Run(WrittenReports.Target("Alone", new MutantVerdict.Survived()))
        );

        await Assert
            .That(reports.Keys)
            .IsEquivalentTo(["mutation-report.json", "mutation-report.sarif", "timings.json"]);
    }

    /// <summary>束ねた対象の構成が run に残り、変更範囲の選択は束ねる前の suite ごとに残ること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_run_names_the_suites_of_a_merged_target_and_their_selections()
    {
        var run = WrittenReports
            .Of(WrittenReports.Run(Merged(), Selected("Alone")))["mutation-report.json"]
            .GetProperty("run");

        await Assert
            .That(
                run.GetProperty("suiteGroups")
                    .EnumerateArray()
                    .Select(group =>
                        $"{group.GetProperty("target")}: {string.Join(',', group.GetProperty("members").EnumerateArray())}"
                    )
            )
            .IsEquivalentTo(["Merged: Unit,Integration"]);
        await Assert
            .That(
                string.Join(
                    ',',
                    run.GetProperty("selection")
                        .EnumerateArray()
                        .Select(selection => selection.GetProperty("target").GetString())
                )
            )
            .IsEqualTo("Unit,Integration,Alone");
    }

    /// <summary>実測が変異を遅い順に並べ、対象ごとに score と、判定に至らなかったかを書くこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Timings_list_the_slowest_mutants_first_and_mark_failed_targets()
    {
        var timings = WrittenReports.Of(TimedRun())["timings.json"];

        await Assert
            .That(
                string.Join(
                    ',',
                    timings
                        .GetProperty("mutants")
                        .EnumerateArray()
                        .Select(mutant => mutant.GetProperty("elapsedMs").GetDouble())
                )
            )
            .IsEqualTo("30,20,10");
        await Assert
            .That(
                timings
                    .GetProperty("targets")
                    .EnumerateArray()
                    .Select(target =>
                        $"{target.GetProperty("name")} failed={target.GetProperty("failed")}"
                    )
            )
            .IsEquivalentTo([
                "Timed failed=False",
                "Even failed=False",
                "Unjudged failed=False",
                "Broken failed=True",
            ]);
        await Assert
            .That(
                timings
                    .GetProperty("targets")
                    .EnumerateArray()
                    .Take(3)
                    .Select(target => target.GetProperty("score"))
                    .Select(score =>
                        score.ValueKind == JsonValueKind.Null ? "-" : $"{score.GetDouble():F2}"
                    )
            )
            .IsEquivalentTo(["0.67", "0.50", "-"]);
    }

    /// <summary>実測の異なる三つの変異を持つ対象と、二つの変異の対象と、未判定の対象と、判定に至らなかった対象の走行</summary>
    private static MutationRunResult TimedRun()
    {
        var failure = new PipelineFailure.NativeBaselineFailed("red");
        MutantVerdict killed = new MutantVerdict.Killed("add-uid"),
            survived = new MutantVerdict.Survived();
        var timed = WrittenReports.Target("Timed", killed, survived, killed) with
        {
            MutantTimings =
            [
                new(new MutantId(0), 20, 1),
                new(new MutantId(1), 30, 2),
                new(new MutantId(2), 10, 1),
            ],
        };
        TargetResult[] targets =
        [
            timed,
            WrittenReports.Target("Even", killed, survived),
            WrittenReports.Target(
                "Unjudged",
                new MutantVerdict.Unjudged(new UnjudgedCause.NotRun())
            ),
        ];
        var run = WrittenReports.Run(targets);
        return run with
        {
            Outcomes = [.. run.Outcomes, new TargetOutcome.Failed("Broken", failure, 5)],
        };
    }

    /// <summary>単体と結合の二つの suite を束ねた対象の確定結果</summary>
    private static TargetResult Merged() =>
        WrittenReports.Target("Merged", new MutantVerdict.Killed("add-uid")) with
        {
            Suites = [Selected("Unit"), Selected("Integration")],
        };

    /// <summary>変更した行だけを検査した対象の確定結果</summary>
    private static TargetResult Selected(string name) =>
        WrittenReports.Target(name, new MutantVerdict.Killed("add-uid")) with
        {
            Selection = new CandidateSelection(new SelectionScope.ExplicitSubset(), [], []),
        };

    /// <summary>実測に並ぶ対象の名前</summary>
    private static string Names(JsonElement timings) =>
        string.Join(
            ',',
            timings
                .GetProperty("targets")
                .EnumerateArray()
                .Select(target => target.GetProperty("name").GetString())
        );
}
