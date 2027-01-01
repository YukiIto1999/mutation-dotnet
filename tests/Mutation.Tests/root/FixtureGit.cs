using Mutation.Infrastructure.Git;

namespace Mutation.Tests;

/// <summary>fixture の repository を作る git の実行</summary>
internal static class FixtureGit
{
    /// <summary>利用者の設定に依らない commit の作者での git の実行</summary>
    /// <param name="root">git を起動する directory</param>
    /// <param name="arguments">git の引数</param>
    /// <returns>標準出力(git が失敗すれば例外)</returns>
    public static string Run(string root, params string[] arguments) =>
        GitCommand
            .Run(
                root,
                [
                    "-c",
                    "user.name=fixture",
                    "-c",
                    "user.email=fixture@example.invalid",
                    .. arguments,
                ]
            )
            .IsFailed(out var failed, out var output)
            ? throw new InvalidOperationException(failed.Failure)
            : output;
}
