using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Git;

/// <summary>git の差分によるファイルと行の解決(対象は基点から変わったもの)</summary>
public sealed class ChangedLinesFromGit : IChangedLines
{
    /// <inheritdoc />
    /// <remarks>
    /// 未追跡ファイルは全行が変わったものとしての扱い
    /// 移動したファイルは削除と追加とみなして移動先の全行が変わったものとしての扱い
    /// 消えたファイルも行の差分を持たない binary のファイルも変わったファイルとして空の範囲で収録
    /// 消えたファイルは <see cref="ChangedLines.Deleted"/> にも掲載
    /// git のどの command が失敗しても返すのは失敗
    /// </remarks>
    public Result<ChangedLines, PipelineFailure> Resolve(string directory, string sinceRef) =>
        Read(directory, sinceRef).IsFailed(out var failed, out var changes)
            ? Result.Failed<PipelineFailure>(new PipelineFailure.SinceUnavailable(failed.Failure))
            : Result.Succeeded(changes);

    /// <summary>基点と作業木の差分と未追跡ファイルの読み取り</summary>
    /// <param name="directory">git の作業木の中にある directory</param>
    /// <param name="sinceRef">差分の基点になる git の参照</param>
    /// <returns>変わったファイルと行か git の失敗の理由</returns>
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
        if (LineDiff(root, baseCommit).IsFailed(out failed, out var diff))
        {
            return failed;
        }

        if (ChangedNames(root, baseCommit).IsFailed(out failed, out var names))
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

        return Result.Succeeded(Changes(root, diff, names, untracked));
    }

    /// <summary>基点から作業木までの 0 行文脈の unified diff(新しい側の接頭辞は固定)</summary>
    /// <param name="root">repository の絶対 path</param>
    /// <param name="baseCommit">差分の基点の commit</param>
    /// <returns>diff の出力か git の失敗の理由</returns>
    private static Result<string, string> LineDiff(string root, string baseCommit) =>
        GitCommand.Run(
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

    /// <summary>基点から作業木までに変わった追跡済みファイルの名前(行の差分を持たないものも対象)</summary>
    /// <param name="root">repository の絶対 path</param>
    /// <param name="baseCommit">差分の基点の commit</param>
    /// <returns>NUL 区切りの相対 path か git の失敗の理由</returns>
    private static Result<string, string> ChangedNames(string root, string baseCommit) =>
        GitCommand.Run(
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

    /// <summary>git の三つの出力を合わせた変わったファイルと行と消えたファイル</summary>
    /// <param name="root">repository の絶対 path</param>
    /// <param name="diff">追跡済みファイルの unified diff</param>
    /// <param name="names">NUL 区切りの変わった追跡済みファイルの相対 path</param>
    /// <param name="untracked">NUL 区切りの未追跡ファイルの相対 path</param>
    /// <returns>行の差分を持たないファイルを空の範囲で含む変更</returns>
    private static ChangedLines Changes(string root, string diff, string names, string untracked)
    {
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

        return new ChangedLines(ranges, deleted);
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
