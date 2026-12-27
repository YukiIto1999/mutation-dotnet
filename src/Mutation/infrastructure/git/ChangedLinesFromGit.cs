using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Git;

/// <summary>git の差分による、基点から変わったファイルと行の解決</summary>
public sealed class ChangedLinesFromGit : IChangedLines
{
    /// <inheritdoc />
    /// <remarks>
    /// 未追跡ファイルは全行が変わったものとする。移動したファイルは削除と追加とみなし、移動先の全行が変わったものとする
    /// 消えたファイルと、行の差分を持たない binary のファイルも、変わったファイルとして空の範囲で含め、消えたファイルは <see cref="ChangedLines.Deleted"/> にも載せる
    /// git のどの command が失敗しても失敗を返す
    /// </remarks>
    public Result<ChangedLines, PipelineFailure> Resolve(string directory, string sinceRef) =>
        Read(directory, sinceRef).IsFailed(out var failed, out var changes)
            ? Result.Failed<PipelineFailure>(new PipelineFailure.SinceUnavailable(failed.Failure))
            : Result.Succeeded(changes);

    /// <summary>基点と作業木の差分と未追跡ファイルの読み取り</summary>
    /// <param name="directory">git の作業木の中にある directory</param>
    /// <param name="sinceRef">差分の基点になる git の参照</param>
    /// <returns>変わったファイルと行か、git の失敗の理由</returns>
    private static Result<ChangedLines, string> Read(string directory, string sinceRef)
    {
        if (GitCommand.TopLevel(directory).IsFailed(out var failed, out var root))
        {
            return failed;
        }

        if (
            GitCommand
                .Run(root, "rev-parse", "--verify", "--end-of-options", $"{sinceRef}^{{commit}}")
                .IsFailed(out failed, out var parsed)
        )
        {
            return failed;
        }

        var baseCommit = parsed.Trim();
        var diffed = GitCommand.Run(
            root,
            "-c",
            "core.quotePath=false",
            "diff",
            "-U0",
            "--no-color",
            "--no-ext-diff",
            "--no-textconv",
            "--no-relative",
            "--no-renames",
            $"--dst-prefix={UnifiedDiff.NewSidePrefix}",
            baseCommit,
            "--"
        );
        if (diffed.IsFailed(out failed, out var diff))
        {
            return failed;
        }

        var named = GitCommand.Run(
            root,
            "diff",
            "--name-only",
            "-z",
            "--no-color",
            "--no-ext-diff",
            "--no-textconv",
            "--no-relative",
            "--no-renames",
            baseCommit,
            "--"
        );
        if (named.IsFailed(out failed, out var names))
        {
            return failed;
        }

        if (
            GitCommand
                .Run(root, "ls-files", "-z", "--others", "--exclude-standard", "--full-name")
                .IsFailed(out failed, out var untracked)
        )
        {
            return failed;
        }

        var ranges = WithUntracked(root, diff, untracked);
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.GetFullPath(Path.Combine(root, name));
            ranges.TryAdd(path, []);
            if (!File.Exists(path))
            {
                deleted.Add(path);
            }
        }

        return Result.Succeeded(new ChangedLines(ranges, deleted));
    }

    /// <summary>追跡済み差分への未追跡ファイルの全行範囲の追加</summary>
    /// <param name="root">repository の絶対 path</param>
    /// <param name="diff">追跡済みファイルの unified diff</param>
    /// <param name="untracked">NUL 区切りの未追跡ファイルの相対 path</param>
    /// <returns>ファイルごとの変更行範囲</returns>
    private static Dictionary<string, IReadOnlyList<LineRange>> WithUntracked(
        string root,
        string diff,
        string untracked
    )
    {
        var ranges = new Dictionary<string, IReadOnlyList<LineRange>>(
            UnifiedDiff.Parse(root, diff.Split('\n')),
            StringComparer.Ordinal
        );
        foreach (var file in untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            ranges[Path.GetFullPath(Path.Combine(root, file))] = [LineRange.WholeFile];
        }

        return ranges;
    }
}
