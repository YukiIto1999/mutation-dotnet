using Mutation.Composition;
using Mutation.Domain;
using Mutation.Infrastructure.Git;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>一時 git repository の作業木と報告から変わった行を判定する組み立て済み経路の検査</summary>
public sealed partial class ChangedLinesGateFacts
{
    /// <summary>書き換えた行と未追跡ファイルの変異だけが選ばれそのうち生存と未被覆が未検出になること</summary>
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

    /// <summary>`--since` の選別が subdirectory から解いても内容の変わったファイルと未追跡ファイルだけを返すこと</summary>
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

    /// <summary>移動したファイルでは内容を変えていない行も含めて全行が変わった行として選ばれること</summary>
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

    /// <summary>基点を解けない場合は変わった行の無い合格ではなく git の失敗を伝える差分の失敗になること</summary>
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

    /// <summary>語と行番号が並び git が移動の前後を対にできるほど似た 10 行</summary>
    private static string NumberedLines(string word) =>
        string.Concat(Enumerable.Range(1, 10).Select(number => $"{word} {number}\n"));
}
