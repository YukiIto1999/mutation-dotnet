using Mutation.Composition;
using Mutation.Domain;
using Mutation.Infrastructure.Git;
using Mutation.Infrastructure.Reports;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>一時 git repository の作業木と報告からの、変わった行の判定の組み立て済み経路の検査</summary>
public sealed partial class ChangedLinesGateFacts
{
    /// <summary>書き換えた行と未追跡ファイルの変異だけが選ばれ、そのうち生存と未被覆が未検出になること</summary>
    [Test]
    public async Task Rewritten_and_untracked_lines_select_their_undetected_mutants()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\ntwo\nthree\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "one\nchanged\nthree\n");
        await repo.WriteAsync("src/sub/New.cs", "fresh\n");
        var report = await repo.WriteReportAsync(
            ("src/A.cs", "A:1", 1, "Survived"),
            ("src/A.cs", "A:2", 2, "Survived"),
            ("src/A.cs", "A:2k", 2, "Killed"),
            ("src/A.cs", "A:3", 3, "NoCoverage"),
            ("src/sub/New.cs", "New:1", 1, "NoCoverage")
        );

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert.That(outcome.IsFailed(out _, out var verdicts)).IsFalse();
        await Assert
            .That(verdicts!.OnChangedLines.Select(m => m.Id).ToArray())
            .IsEquivalentTo(["A:2", "A:2k", "New:1"]);
        await Assert
            .That(verdicts.Undetected.Select(m => m.Id).ToArray())
            .IsEquivalentTo(["A:2", "New:1"]);
    }

    /// <summary>`--since` の選別が、subdirectory から解いても内容の変わったファイルと未追跡ファイルだけを返すこと</summary>
    [Test]
    public async Task Since_selects_changed_and_untracked_files_from_a_subdirectory()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\n");
        await repo.WriteAsync("src/sub/Same.cs", "same\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "two\n");
        await repo.WriteAsync("src/sub/New.cs", "fresh\n");

        var resolved = new ChangedLinesFromGit().Resolve(
            Path.Combine(repo.Root, "src", "sub"),
            baseRef
        );

        await Assert.That(resolved.IsFailed(out _, out var changes)).IsFalse();
        var files = changes!.Files;
        await Assert
            .That(files.Order(StringComparer.Ordinal).ToArray())
            .IsEquivalentTo([repo.PathOf("src/A.cs"), repo.PathOf("src/sub/New.cs")]);
    }

    /// <summary>先行する挿入と削除で行番号がずれても新しい側の変更行を選ぶこと</summary>
    [Test]
    public async Task Shifted_hunks_select_new_side_lines_not_old_coordinates()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "first\nremoved\nthird\nfourth\nfifth\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "inserted\nfirst\nthird\nfourth\nchanged\nfifth\n");
        var report = await repo.WriteReportAsync(
            ("src/A.cs", "inserted", 1, "Survived"),
            ("src/A.cs", "old-coordinate", 4, "Survived"),
            ("src/A.cs", "changed", 5, "NoCoverage"),
            ("src/A.cs", "unchanged", 6, "Survived")
        );

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert.That(outcome.IsFailed(out _, out var verdicts)).IsFalse();
        await Assert
            .That(verdicts!.Undetected.Select(mutant => mutant.Id).ToArray())
            .IsEquivalentTo(["inserted", "changed"]);
    }

    /// <summary>移動したファイルが、内容を変えていない行も含めて全行を変わった行として選ばれること</summary>
    [Test]
    public async Task Moved_files_count_every_line_as_changed()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/Kept.cs", NumberedLines("kept"));
        await repo.WriteAsync("src/Edited.cs", NumberedLines("edited"));
        var baseRef = repo.CommitAll();
        repo.Move("src/Kept.cs", "src/moved/Kept.cs");
        repo.Move("src/Edited.cs", "src/moved/Edited.cs");
        await repo.WriteAsync(
            "src/moved/Edited.cs",
            NumberedLines("edited").Replace("edited 2\n", "rewritten 2\n")
        );
        var report = await repo.WriteReportAsync(
            ("src/moved/Kept.cs", "kept", 9, "Survived"),
            ("src/moved/Edited.cs", "edited-elsewhere", 9, "NoCoverage")
        );

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert.That(outcome.IsFailed(out _, out var verdicts)).IsFalse();
        await Assert
            .That(verdicts!.Undetected.Select(mutant => mutant.Id).ToArray())
            .IsEquivalentTo(["kept", "edited-elsewhere"]);
    }

    /// <summary>解けない基点が、変わった行の無い合格でなく、git の失敗を伝える差分の失敗になること</summary>
    [Test]
    public async Task Unknown_base_ref_fails_instead_of_passing()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\n");
        repo.CommitAll();
        var report = await repo.WriteReportAsync(("src/A.cs", "A:1", 1, "Survived"));

        var outcome = BuildCore.Create().ChangedLines.Execute(report, "no-such-ref");

        var reason =
            outcome.IsFailed(out var failed, out _)
            && failed.Failure is PipelineFailure.SinceUnavailable { Reason: var text }
                ? text
                : null;
        await Assert.That(reason).Contains("no-such-ref");
    }

    /// <summary>git の option に見える基点を commit とみなさず失敗にすること</summary>
    [Test]
    public async Task Git_option_is_not_accepted_as_a_base_ref()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\n");
        repo.CommitAll();
        var report = await repo.WriteReportAsync(("src/A.cs", "A:1", 1, "Survived"));

        var outcome = BuildCore.Create().ChangedLines.Execute(report, "--cached");

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.SinceUnavailable
            )
            .IsTrue();
    }

    /// <summary>無い報告が、読めない報告の失敗になること</summary>
    [Test]
    public async Task Missing_report_is_unreadable()
    {
        var repo = CreateRepository();

        var outcome = BuildCore.Create().ChangedLines.Execute(repo.PathOf("missing.json"), "HEAD");

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.ReportUnreadable
            )
            .IsTrue();
    }

    /// <summary>変わった行の変異が Pending の報告で、未検出がなければ、合格にならず判定できない失敗になること</summary>
    [Test]
    public async Task Pending_mutant_on_a_changed_line_is_not_a_pass()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\ntwo\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "one\nchanged\n");
        var report = await repo.WriteReportAsync(
            ("src/A.cs", "A:2", 2, "Pending"),
            ("src/A.cs", "A:1", 1, "Survived")
        );

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.UnjudgedOnChangedLines { Count: 1 }
            )
            .IsTrue();
    }

    /// <summary>未分析の影響範囲を残した報告で、変わった行が Pending だけのとき、判定できない失敗がその影響範囲を残すこと</summary>
    [Test]
    public async Task Pending_only_changed_lines_keep_the_unanalysed_scope_in_the_failure()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\ntwo\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "one\nchanged\n");
        var report = await repo.WriteReportLeavingTestsUnanalysedAsync(
            ("src/A.cs", "A:2", 2, "Pending"),
            ("src/A.cs", "A:1", 1, "Survived")
        );

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure
                        is PipelineFailure.UnjudgedOnChangedLines
                        {
                            Count: 1,
                            Unanalysed: ["T: test-changed 1 件"]
                        }
            )
            .IsTrue();
    }

    /// <summary>準備に失敗した走行が書いた報告が、変異を持たなくても、変わった行の合格にならず、失敗した対象を名指す失敗になること</summary>
    [Test]
    public async Task Report_written_for_a_failed_run_is_not_a_pass()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\ntwo\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "one\nchanged\n");
        var report = WriteRunReport(
            repo,
            new TargetOutcome.Failed("T", new PipelineFailure.BuildFailed("error CS0001"), 0)
        );

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert
            .That(
                outcome.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.ReportOfFailedRun { Targets: ["T"] }
            )
            .IsTrue();
    }

    /// <summary>全対象が判定に至り、変異を一件も生成しなかった走行が書いた報告が、変異のない正当な結果として、変わった行の合格になること</summary>
    [Test]
    public async Task Report_written_for_a_complete_run_without_mutants_is_a_pass()
    {
        var repo = CreateRepository();
        await repo.WriteAsync("src/A.cs", "one\ntwo\n");
        var baseRef = repo.CommitAll();
        await repo.WriteAsync("src/A.cs", "one\nchanged\n");
        var empty = new TargetResult(
            "T",
            [],
            new Dictionary<MutantId, MutantVerdict>(),
            [],
            TargetTimings.None,
            [],
            0,
            new Dictionary<MutantId, DetectionRow>()
        );
        var report = WriteRunReport(repo, new TargetOutcome.Completed(empty));

        var outcome = BuildCore.Create().ChangedLines.Execute(report, baseRef);

        await Assert
            .That(!outcome.IsFailed(out _, out var verdicts) && verdicts.OnChangedLines.Count == 0)
            .IsTrue();
    }

    /// <summary>この道具の報告の書き出しで、指定の帰結を持つ走行の報告を repository の root を基準に書いた、その path</summary>
    private static string WriteRunReport(TempRepository repo, params TargetOutcome[] outcomes)
    {
        var directory = repo.PathOf("run-report");
        ReportBundle.Write(
            new MutationRunResult(outcomes, new PhaseTimings(0, 0, 0, 0, 0, 0)),
            repo.Root,
            directory
        );
        return Path.Combine(directory, "mutation-report.json");
    }

    /// <summary>git が移動の前後を対にできるほど似た、語と行番号を並べた 10 行</summary>
    private static string NumberedLines(string word) =>
        string.Concat(Enumerable.Range(1, 10).Select(number => $"{word} {number}\n"));
}
