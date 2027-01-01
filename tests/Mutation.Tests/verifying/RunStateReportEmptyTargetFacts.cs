using Mutation.Domain;
using TUnit.Core;
using static Mutation.Tests.RunStateReports;

namespace Mutation.Tests;

/// <summary>変異が一件も無い対象が run の記録にどう残るかの検査</summary>
public sealed class RunStateReportEmptyTargetFacts
{
    /// <summary>
    /// 変異が一件も無い対象が build の有無と 0 件の理由とともに run に残ること
    /// 変異のある対象は載らないこと
    /// </summary>
    [Test]
    public async Task Targets_without_mutants_are_reported_with_the_reason_they_are_empty()
    {
        TargetResult Empty(string name, SelectionScope? scope, UnbuiltReason? unbuilt = null) =>
            Target([]) with
            {
                Name = name,
                Selection = scope is null ? null : new CandidateSelection(scope, [], []),
                Unbuilt = unbuilt,
            };
        TargetResult[] targets =
        [
            Target([new MutantVerdict.Killed("Calc.Add")]),
            Empty("Constants", null),
            Empty("Whole", new SelectionScope.FullProduction()),
            Empty("Untouched", new SelectionScope.NoImpact()),
            Empty("Comment", new SelectionScope.ExplicitSubset()),
            Empty(
                "Skipped",
                new SelectionScope.ExplicitSubset(),
                new UnbuiltReason.NoChangedSource()
            ),
            Target([]) with
            {
                Name = "Grouped",
                Suites = [Empty("Grouped (A)", new SelectionScope.ExplicitSubset())],
            },
        ];

        var (report, _) = Written(WrittenReports.Run(targets));

        await Assert
            .That(
                report
                    .GetProperty("run")
                    .GetProperty("emptyTargets")
                    .EnumerateArray()
                    .Select(entry =>
                        $"{entry.GetProperty("target")} {entry.GetProperty("reason")} {entry.GetProperty("built")}"
                    )
                    .ToArray()
            )
            .IsEquivalentTo([
                "Constants no-mutable-code True",
                "Whole no-mutable-code True",
                "Untouched no-impact True",
                "Comment no-mutant-on-changed-lines True",
                "Skipped no-changed-source False",
                "Grouped no-mutant-on-changed-lines True",
            ]);
    }
}
