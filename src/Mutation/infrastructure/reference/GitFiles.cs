using Mutation.Domain;
using Mutation.Infrastructure.Git;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路の作業木における入力候補と無視された path の特定</summary>
internal static class GitFiles
{
    /// <summary>directory を含む git の作業木の root</summary>
    /// <param name="directory">起点の directory</param>
    /// <returns>作業木の root の絶対 path か、作業木の外の失敗</returns>
    public static Result<string, ReferenceFailure> TopLevel(string directory) =>
        Rooted(GitCommand.TopLevel(directory));

    /// <summary>複写候補の file と無視 path の列挙</summary>
    /// <remarks>
    /// 複写候補には作業木で削除済みの追跡 file も含まれる。
    /// 道具の出力先の追跡していない file は走行中に道具が書き換えるので、複写候補に入れない
    /// </remarks>
    /// <param name="root">git の作業木の中の directory</param>
    /// <param name="output">道具の出力先の絶対 path。入力と区別できなければ不在</param>
    /// <returns>root 相対の複写候補と無視 path の組か git の失敗</returns>
    public static Result<(string[] Files, string[] Ignored), ReferenceFailure> List(
        string root,
        string? output
    )
    {
        var trackedRun = Run(root, "ls-files", "-z", "--cached");
        if (trackedRun.IsFailed(out var failed, out var tracked))
        {
            return failed;
        }

        var untrackedRun = Run(root, "ls-files", "-z", "--others", "--exclude-standard");
        if (untrackedRun.IsFailed(out failed, out var untracked))
        {
            return failed;
        }

        // 照合できない directory の中身を列挙しないため無視対象は directory 単位
        var ignoredRun = Run(
            root,
            "ls-files",
            "-z",
            "--others",
            "--ignored",
            "--exclude-standard",
            "--directory"
        );
        if (ignoredRun.IsFailed(out failed, out var ignored))
        {
            return failed;
        }

        // 併合の途中の file は、追跡中の一覧に版ごとに並ぶ
        string[] files =
        [
            .. Paths(tracked)
                .Concat(Paths(untracked).Where(IsInput))
                .Distinct(StringComparer.Ordinal),
        ];
        return Result.Succeeded((files, Paths(ignored)));

        bool IsInput(string path) =>
            output is null || !WorkspacePaths.Contains(output, Path.GetFullPath(path, root));
    }

    /// <summary>Git の出力から得た相対 path の、Git が並べた順の列</summary>
    /// <param name="output">NUL で区切られた path の出力</param>
    /// <returns>実行環境の区切りを使う path の列</returns>
    private static string[] Paths(string output) =>
        [
            .. output
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Replace('/', Path.DirectorySeparatorChar)),
        ];

    /// <summary>作業木の path の一覧を取る git の実行</summary>
    private static Result<string, ReferenceFailure> Run(
        string root,
        params IReadOnlyList<string> arguments
    ) => Rooted(GitCommand.Run(root, arguments));

    /// <summary>git の失敗の、作業木を特定できない失敗としての返却</summary>
    private static Result<string, ReferenceFailure> Rooted(Result<string, string> run) =>
        run.IsFailed(out var failed, out var output)
            ? Result.Failed(new ReferenceFailure("roots", failed.Failure))
            : Result.Succeeded(output);
}
