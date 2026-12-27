using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>互換 schema の報告の書き出しの検査</summary>
public sealed class StrykerReportFacts
{
    /// <summary>報告内の相対 path の基準</summary>
    private const string ProjectRoot = "/repo";

    /// <summary>連番順の三件のテストの素性</summary>
    private static readonly TestCaseInfo[] Tests =
    [
        new(new TestIndex(0), "Calc.Add", 1),
        new(new TestIndex(1), "Calc.Sub", 1),
        new(new TestIndex(2), "Calc.Mul", 1),
    ];

    /// <summary>検出テストと実行計画を被覆の観測から区別する報告</summary>
    /// <remarks>二件のテストが検出する変異と一件だけが検出する変異と生存した変異の対比</remarks>
    [Test]
    public async Task Detection_rows_write_every_failing_test_to_killed_by()
    {
        var mutants = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = new MutantVerdict.Killed("Calc.Sub"),
                [new MutantId(1)] = new MutantVerdict.Killed("Calc.Add"),
                [new MutantId(2)] = new MutantVerdict.Survived(),
            },
            new Dictionary<MutantId, DetectionRow>
            {
                [new MutantId(0)] = Row(planned: [0, 1, 2], failed: [1, 2], notRun: []),
                [new MutantId(1)] = Row(planned: [0, 1], failed: [0], notRun: []),
                [new MutantId(2)] = Row(planned: [2], failed: [], notRun: []),
            }
        );

        await Assert.That(Strings(mutants[0], "killedBy")).IsEqualTo("Calc.Sub,Calc.Mul");
        await Assert
            .That(Strings(mutants[0], "plannedTestIds"))
            .IsEqualTo("Calc.Add,Calc.Sub,Calc.Mul");
        await Assert.That(mutants[0].TryGetProperty("coveredBy", out _)).IsFalse();
        await Assert.That(mutants[0].GetProperty("testsCompleted").GetInt32()).IsEqualTo(3);
        await Assert.That(Strings(mutants[1], "killedBy")).IsEqualTo("Calc.Add");
        await Assert.That(mutants[1].GetProperty("testsCompleted").GetInt32()).IsEqualTo(2);
        await Assert.That(Strings(mutants[2], "killedBy")).IsEqualTo("");
        await Assert.That(Strings(mutants[2], "plannedTestIds")).IsEqualTo("Calc.Mul");
        await Assert.That(mutants.Any(m => m.TryGetProperty("statusReason", out _))).IsFalse();
    }

    /// <summary>未実行のテストが残った行が完了数を減らし未実行のテストを statusReason で名指しすること</summary>
    [Test]
    public async Task Incomplete_rows_name_the_tests_that_did_not_run()
    {
        var mutants = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = new MutantVerdict.TimedOut(),
            },
            new Dictionary<MutantId, DetectionRow>
            {
                [new MutantId(0)] = Row(planned: [0, 1, 2], failed: [], notRun: [1, 2]),
            }
        );

        await Assert
            .That(Strings(mutants[0], "plannedTestIds"))
            .IsEqualTo("Calc.Add,Calc.Sub,Calc.Mul");
        await Assert.That(Strings(mutants[0], "notRunTestIds")).IsEqualTo("Calc.Sub,Calc.Mul");
        await Assert.That(mutants[0].GetProperty("testsCompleted").GetInt32()).IsEqualTo(1);
        await Assert
            .That(mutants[0].GetProperty("statusReason").GetString())
            .IsEqualTo("Detection matrix incomplete; not run: Calc.Sub, Calc.Mul");
    }

    /// <summary>worker の終了で未完了になった行の検出件数からの排除</summary>
    [Test]
    public async Task A_worker_exit_does_not_identify_a_killing_test()
    {
        var mutants = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = new MutantVerdict.Unjudged(
                    new UnjudgedCause.RunnerFailure("worker exited")
                ),
            },
            new Dictionary<MutantId, DetectionRow>
            {
                [new MutantId(0)] = Row(planned: [0], failed: [], notRun: [0]),
            }
        );

        await Assert.That(Strings(mutants[0], "killedBy")).IsEqualTo("");
        await Assert.That(mutants[0].GetProperty("status").GetString()).IsEqualTo("Pending");
        await Assert.That(mutants[0].GetProperty("testsCompleted").GetInt32()).IsEqualTo(0);
    }

    /// <summary>最終応答の前に止まった隔離実行が観測した失敗を、単一 suite の対象の検出テストに混ぜないこと</summary>
    [Test]
    public async Task Failures_seen_by_a_matrix_run_without_a_final_response_are_not_killers()
    {
        var mutants = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = new MutantVerdict.Killed("Calc.Sub"),
            },
            new Dictionary<MutantId, DetectionRow>
            {
                [new MutantId(0)] = Row(planned: [1, 2], failed: [2], notRun: []) with
                {
                    MissingFinal = true,
                },
            }
        );

        await Assert.That(Strings(mutants[0], "killedBy")).IsEqualTo("Calc.Sub");
        await Assert.That(mutants[0].GetProperty("matrixComplete").GetBoolean()).IsFalse();
    }

    /// <summary>suite を束ねた対象だけが、行の失敗に別 suite が証明した検出テストを足し、engine を per-suite と書くこと</summary>
    /// <param name="merged">suite を束ねた対象か</param>
    /// <param name="killers">killedBy に書くテストのコンマ区切り</param>
    /// <param name="engine">engine に書く判定経路</param>
    [Test]
    [Arguments(false, "Calc.Sub", "schemata")]
    [Arguments(true, "Calc.Sub,Calc.Add", "per-suite")]
    public async Task Only_a_merged_target_keeps_the_witness_beside_the_failing_tests(
        bool merged,
        string killers,
        string engine
    )
    {
        var mutants = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = new MutantVerdict.Killed("Calc.Add"),
            },
            new Dictionary<MutantId, DetectionRow>
            {
                [new MutantId(0)] = Row(planned: [1], failed: [1], notRun: []),
            },
            shape: merged ? target => target with { Suites = [target] } : null
        );

        await Assert.That(Strings(mutants[0], "killedBy")).IsEqualTo(killers);
        await Assert.That(mutants[0].GetProperty("engine").GetString()).IsEqualTo(engine);
    }

    /// <summary>検出行列の行がない変異が最初の検出テストだけを書き行列の欄を書かないこと</summary>
    [Test]
    public async Task Mutants_without_a_row_keep_the_first_failure_report()
    {
        var mutants = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = new MutantVerdict.Killed("Calc.Sub"),
                [new MutantId(1)] = new MutantVerdict.Survived(),
            },
            new Dictionary<MutantId, DetectionRow>()
        );

        await Assert.That(Strings(mutants[0], "killedBy")).IsEqualTo("Calc.Sub");
        await Assert.That(Strings(mutants[1], "killedBy")).IsEqualTo("");
        await Assert
            .That(
                mutants
                    .SelectMany(m => m.EnumerateObject().Select(p => p.Name))
                    .Intersect(["coveredBy", "testsCompleted", "statusReason"])
            )
            .IsEmpty();
    }

    /// <summary>変異で増えたテストの検出が、報告の testFiles にそのテストを一件だけ足し、killedBy の参照先が必ずあること</summary>
    [Test]
    public async Task A_killer_outside_the_original_roster_is_listed_once_by_its_name()
    {
        var added = new MutantVerdict.Killed("added-id") { KillerName = "Calc.Add(row: 3)" };
        var tests = await WriteAsync(
            new Dictionary<MutantId, MutantVerdict>
            {
                [new MutantId(0)] = added,
                [new MutantId(1)] = added,
                [new MutantId(2)] = new MutantVerdict.Killed("Calc.Sub"),
            },
            new Dictionary<MutantId, DetectionRow>(),
            report => report.GetProperty("testFiles").GetProperty("T").GetProperty("tests")
        );

        await Assert
            .That(
                tests
                    .Select(test =>
                        $"{test.GetProperty("id").GetString()}={test.GetProperty("name").GetString()}"
                    )
                    .ToArray()
            )
            .IsEquivalentTo([
                "Calc.Add=Calc.Add",
                "Calc.Sub=Calc.Sub",
                "Calc.Mul=Calc.Mul",
                "added-id=Calc.Add(row: 3)",
            ]);
    }

    /// <summary>`--since` の選別が未分析にした関係が、報告の run.selection に残り、読み戻した報告から取り出せること</summary>
    [Test]
    public async Task The_selection_that_left_scope_unanalysed_survives_a_report_round_trip()
    {
        var selection = new CandidateSelection(
            new SelectionScope.ExplicitSubset(),
            [new ImpactReason(new ImpactRelation.ProductionChanged(), ["/repo/src/A.cs"])],
            [
                new ImpactReason(
                    new ImpactRelation.TestChanged(),
                    ["/repo/tests/ATests.cs", "/repo/tests/BTests.cs"]
                ),
            ]
        );
        var target = new TargetResult(
            "T",
            [],
            new Dictionary<MutantId, MutantVerdict>(),
            Tests,
            TargetTimings.None,
            [],
            0,
            new Dictionary<MutantId, DetectionRow>(),
            selection
        );
        var result = new MutationRunResult(
            [new TargetOutcome.Completed(target)],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.json");
        try
        {
            StrykerReport.Write(result, ProjectRoot, path);
            var json = await File.ReadAllTextAsync(path);
            using var document = JsonDocument.Parse(json);
            var recorded = StrykerReport.Parse(json, path);
            var written = document.RootElement.GetProperty("run").GetProperty("selection")[0];

            await Assert.That(written.GetProperty("scope").GetString()).IsEqualTo("changed-lines");
            await Assert
                .That(written.GetProperty("unanalysed")[0].GetProperty("relation").GetString())
                .IsEqualTo("test-changed");
            await Assert.That(recorded.IsFailed(out _, out var report)).IsFalse();
            await Assert
                .That(report!.Unanalysed!.ToArray())
                .IsEquivalentTo(["T: test-changed 2 件"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>指定の判定と行を持つ対象一件の報告の書き出しと変異の連番順の読み戻し</summary>
    /// <param name="verdicts">変異の連番から確定結果への対応</param>
    /// <param name="detections">変異の連番から検出行列の行への対応</param>
    /// <param name="read">報告から読む配列。不在なら変異の列</param>
    /// <param name="shape">書き出す前の対象の結果の変え方。不在ならそのまま</param>
    /// <returns>書き出した報告から読んだ配列</returns>
    private static async Task<JsonElement[]> WriteAsync(
        Dictionary<MutantId, MutantVerdict> verdicts,
        Dictionary<MutantId, DetectionRow> detections,
        Func<JsonElement, JsonElement>? read = null,
        Func<TargetResult, TargetResult>? shape = null
    )
    {
        var mutants = verdicts
            .Keys.Select(id => new Mutant(
                id,
                "BinaryOperatorMutator",
                "/repo/src/A.cs",
                new SourceSpan(1, 1, 1, 5),
                "a + b",
                "a - b",
                false
            ))
            .ToArray();
        var target = new TargetResult(
            "T",
            mutants,
            verdicts,
            Tests,
            TargetTimings.None,
            [],
            0,
            detections
        );
        var result = new MutationRunResult(
            [new TargetOutcome.Completed(shape?.Invoke(target) ?? target)],
            new PhaseTimings(0, 0, 0, 0, 0, 0)
        );
        var path = Path.Combine(Path.GetTempPath(), $"mutation-report-{Guid.NewGuid():N}.json");
        try
        {
            StrykerReport.Write(result, ProjectRoot, path);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            read ??= report =>
                report.GetProperty("files").GetProperty("src/A.cs").GetProperty("mutants");
            return read(document.RootElement).EnumerateArray().Select(m => m.Clone()).ToArray();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>名簿の連番による検出行列の行の組み立て</summary>
    /// <param name="planned">実行を求めたテストの連番</param>
    /// <param name="failed">失敗したテストの連番</param>
    /// <param name="notRun">結果を観測できなかったテストの連番</param>
    /// <returns>指定の連番を持つ行</returns>
    private static DetectionRow Row(int[] planned, int[] failed, int[] notRun) =>
        new(Indexes(planned), Indexes(failed), Indexes(notRun));

    /// <summary>整数からのテスト連番の列</summary>
    /// <param name="values">連番の値</param>
    /// <returns>指定順のテスト連番の列</returns>
    private static TestIndex[] Indexes(int[] values) =>
        values.Select(v => new TestIndex(v)).ToArray();

    /// <summary>文字列の配列の欄の順序を保つ連結</summary>
    /// <param name="mutant">報告の変異一件</param>
    /// <param name="name">欄の名前</param>
    /// <returns>要素をコンマで区切った文字列</returns>
    private static string Strings(JsonElement mutant, string name) =>
        string.Join(',', mutant.GetProperty(name).EnumerateArray().Select(e => e.GetString()));
}
