using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;
using TypeModeling.Domain;
using static Mutation.Tests.ChangedLinesJudgeScene;

namespace Mutation.Tests;

/// <summary>報告が未分析として残した影響の関係が、変わった行の判定の失敗と合格のどちらにも添えられることの検査</summary>
public sealed class JudgeChangedLinesUnanalysedFacts
{
    /// <summary>未判定だけが変わった行にあり合否を決められないときも、報告が未分析にした影響の関係が失敗に残ること</summary>
    [Test]
    public async Task Indeterminate_gate_keeps_the_unanalysed_scope_of_the_report()
    {
        var judge = JudgeWithUnanalysed(
            ["Target: test-changed 1 件"],
            new RecordedMutant(
                "T:1",
                Path.GetFullPath("/repo/A.cs"),
                new SourceSpan(10, 1, 10, 2),
                "M",
                "r",
                new MutantVerdict.Unjudged(new UnjudgedCause.NotRun())
            )
        );

        var outcome = judge.Execute("report.json", "base-ref");

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.UnjudgedOnChangedLines
                        {
                            Count: 1,
                            Unanalysed: ["Target: test-changed 1 件"]
                        }
            )
            .IsTrue();
    }

    /// <summary>報告が未分析として残した影響の関係が、合格の判定にも添えられ、判定が影響する範囲を含まないことを示せること</summary>
    [Test]
    public async Task Unanalysed_scope_recorded_by_the_report_accompanies_the_verdicts()
    {
        var judge = new JudgeChangedLines(
            new FakeReports(
                Result.Succeeded(
                    new RecordedReport(
                        "/repo",
                        [
                            new RecordedMutant(
                                "T:1",
                                Path.GetFullPath("/repo/A.cs"),
                                new SourceSpan(10, 1, 10, 2),
                                "M",
                                "r",
                                new MutantVerdict.Killed("Calc.Add")
                            ),
                        ],
                        ["Target: test-changed 1 件"]
                    )
                )
            ),
            new FakeChangedLines(
                Result.Succeeded(
                    new ChangedLines(
                        new Dictionary<string, IReadOnlyList<LineRange>>(StringComparer.Ordinal)
                        {
                            [Path.GetFullPath("/repo/A.cs")] = [new LineRange(10, 10)],
                        }
                    )
                )
            )
        );

        var outcome = judge.Execute("report.json", "base-ref");

        await Assert.That(outcome.IsFailed(out _, out var verdicts)).IsFalse();
        await Assert
            .That(verdicts!.Unanalysed.ToArray())
            .IsEquivalentTo(["Target: test-changed 1 件"]);
    }
}
