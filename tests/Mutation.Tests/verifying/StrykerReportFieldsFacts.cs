using System.Text.Json;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>互換レポートの、対象をまたぐ識別子と、変異ごとの欄を書く条件の検査</summary>
public sealed class StrykerReportFieldsFacts
{
    /// <summary>対象が複数ある走行では、同じ runner の識別子を持つテストを、対象の名前で区別して参照すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Tests_of_several_targets_are_told_apart_by_the_target_name()
    {
        var killed = new MutantVerdict.Killed("add-uid");
        var report = WrittenReports.Of(
            WrittenReports.Run(
                WrittenReports.Target("Unit (net10.0)", killed),
                WrittenReports.Target("Other", killed)
            )
        )["mutation-report.json"];

        await Assert
            .That(
                report
                    .GetProperty("files")
                    .GetProperty("src/A.cs")
                    .GetProperty("mutants")
                    .EnumerateArray()
                    .Select(mutant => mutant.GetProperty("killedBy")[0].GetString()!)
            )
            .IsEquivalentTo(["Unit%20%28net10.0%29/add-uid", "Other/add-uid"]);
        await Assert
            .That(
                report
                    .GetProperty("testFiles")
                    .GetProperty("Other")
                    .GetProperty("tests")[0]
                    .GetProperty("id")
                    .GetString()
            )
            .IsEqualTo("Other/add-uid");
    }

    /// <summary>互換の表示が読む欄として、schema の版、言語、変異した file の本文を持ち、読めない file の本文は空にすること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Files_carry_their_language_and_source_for_the_viewer()
    {
        var file = Path.Combine(
            Path.GetTempPath(),
            $"mutation-report-source-{Guid.NewGuid():N}.cs"
        );
        try
        {
            await File.WriteAllTextAsync(file, "class A;");
            var target = WrittenReports.Target(
                "T",
                new MutantVerdict.Survived(),
                new MutantVerdict.Survived()
            );
            target = target with
            {
                Mutants = [target.Mutants[0], target.Mutants[1] with { FilePath = file }],
            };

            var report = WrittenReports.Of(WrittenReports.Run(target))["mutation-report.json"];

            await Assert.That(report.GetProperty("schemaVersion").GetString()).IsEqualTo("2");
            await Assert
                .That(
                    report
                        .GetProperty("files")
                        .EnumerateObject()
                        .Select(entry =>
                            $"{entry.Value.GetProperty("language")}:{entry.Value.GetProperty("source")}"
                        )
                )
                .IsEquivalentTo(["cs:", "cs:class A;"]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>テストの runtimeId が、報告用に名前空間を付ける前の runner の識別子であること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Tests_keep_the_identifier_the_runner_gave_them()
    {
        var target = WrittenReports.Target("T", new MutantVerdict.Survived());
        target = target with
        {
            Tests = [target.Tests[0] with { NativeId = "native-uid" }, target.Tests[1]],
        };

        var tests = WrittenReports
            .Of(WrittenReports.Run(target))["mutation-report.json"]
            .GetProperty("testFiles")
            .GetProperty("T")
            .GetProperty("tests");

        await Assert
            .That(
                tests
                    .EnumerateArray()
                    .Select(test => $"{test.GetProperty("id")}={test.GetProperty("runtimeId")}")
            )
            .IsEquivalentTo(["add-uid=native-uid", "sub-uid=sub-uid"]);
    }

    /// <summary>schemata の対照で観測した被覆は、単体ソースで判定した変異には書かず、検査器が拒否した変異の proof は probe になること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Schemata_coverage_is_not_attributed_to_source_mutants()
    {
        var target = WrittenReports.Target(
            "T",
            new MutantVerdict.Survived(),
            new MutantVerdict.Survived(),
            new MutantVerdict.CompileError()
        );
        var covered = target.Mutants.ToDictionary(
            mutant => mutant.Id,
            _ => (IReadOnlyList<TestIndex>)[new TestIndex(1)]
        );

        var mutants = WrittenReports.Mutants(
            target with
            {
                Coverage = new CoverageMap(covered, new HashSet<MutantId>(), null),
                SourceMutantIds = new HashSet<MutantId> { new(1), new(2) },
                ProbeMutantIds = new HashSet<MutantId> { new(2) },
            }
        );

        await Assert.That(mutants[0].GetProperty("coveredBy")[0].GetString()).IsEqualTo("sub-uid");
        await Assert
            .That(mutants.Skip(1).Any(mutant => mutant.TryGetProperty("coveredBy", out _)))
            .IsFalse();
        await Assert.That(mutants[2].GetProperty("proof").GetString()).IsEqualTo("probe");
    }

    /// <summary>検出行列の行が欠けた理由を、欠けた suite、最終応答の不在の順に書き、該当しない欄は書かないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Incomplete_matrix_rows_say_what_is_missing()
    {
        var run = new InterruptedMatrixRun(Guid.Empty, [new(0)], [new(1)]);
        var complete = new DetectionRow([new(0), new(1)], [], []);

        var mutants = Rows(
            new MutantVerdict.Survived(),
            complete with
            {
                MissingSuites = ["Unit", "Integration"],
                MissingFinal = true,
            },
            complete with
            {
                MissingFinal = true,
                InterruptedRuns = [run],
            },
            complete
        );

        await Assert
            .That(mutants.Take(2).Select(mutant => mutant.GetProperty("statusReason").GetString()!))
            .IsEquivalentTo([
                "Detection matrix incomplete; missing rows from suites: Unit, Integration",
                "Detection matrix incomplete; no final response from the isolated run",
            ]);
        await Assert.That(Present(mutants, "matrixMissingSuites")).IsEqualTo("0");
        await Assert.That(Present(mutants, "interruptedMatrixRuns")).IsEqualTo("1");
        await Assert.That(Present(mutants, "statusReason")).IsEqualTo("0,1");
        var interrupted = mutants[1].GetProperty("interruptedMatrixRuns")[0];
        await Assert
            .That(
                $"{interrupted.GetProperty("passedTestIds")[0]}/{interrupted.GetProperty("failedTestIds")[0]}"
            )
            .IsEqualTo("add-uid/sub-uid");
    }

    /// <summary>検出と判定しなかった変異は、行に失敗が残っていても検出したテストを持たないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_a_killed_mutant_names_killing_tests()
    {
        var failed = new DetectionRow([new(0), new(1)], [new(0)], [new(1)]);

        await Assert
            .That(
                Rows(new MutantVerdict.TimedOut(), failed)[0]
                    .GetProperty("killedBy")
                    .GetArrayLength()
            )
            .IsEqualTo(0);
        await Assert
            .That(
                Rows(new MutantVerdict.Killed("sub-uid"), failed)[0]
                    .GetProperty("killedBy")[0]
                    .GetString()
            )
            .IsEqualTo("add-uid");
    }

    /// <summary>同じ判定の変異が、連番順に指定の行を持つ対象の、報告の変異の列</summary>
    private static JsonElement[] Rows(MutantVerdict verdict, params DetectionRow[] rows) =>
        WrittenReports.Mutants(
            WrittenReports.Target("T", [.. rows.Select(_ => verdict)]) with
            {
                Detections = rows.Index()
                    .ToDictionary(row => new MutantId(row.Index), row => row.Item),
            }
        );

    /// <summary>指定の欄を持つ変異の連番</summary>
    private static string Present(JsonElement[] mutants, string field) =>
        string.Join(
            ',',
            mutants
                .Index()
                .Where(mutant => mutant.Item.TryGetProperty(field, out _))
                .Select(mutant => mutant.Index)
        );
}
