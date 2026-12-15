using System.Diagnostics;
using Mutation.Domain;
using Mutation.Infrastructure.Git;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class IgnoredInputsFacts
{
    /// <summary>作業木に置く file の root 相対 path。`a/b/Source.cs` 以外は Git が無視し、元の隔離 build は再生成しない</summary>
    /// <remarks>`stale` は無視対象だけを含むので Git は directory 一件に畳む</remarks>
    private static readonly string[] Files =
        ["a/b/Source.cs", ".devenv/state", "reports/mutation/report.json", "reports/other.txt", "a/b/bin/Tool.dll", "a/b/data/fixture.txt", "stale/bin/Old.dll"];

    /// <summary>宣言に合う無視対象だけを根拠なしに省き、宣言に合わない無視対象は従来どおり拒むこと</summary>
    /// <param name="declared">`--omit-ignored` に渡す `,` 区切りの glob</param>
    /// <param name="refused">拒む root 相対の path。wildcard の glob が届く directory は中身を照合するので、診断はその中の path を示しうる。全て省けるなら空</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(".devenv,reports/mutation,reports/other.txt,**/bin,a/b/data", "")]
    [Arguments(".devenv,reports/**,**/bin,a/b/data", "")]
    [Arguments("reports/mutation,reports/other.txt,**/bin,a/b/data", ".devenv")]
    [Arguments(".devenv,reports/mutation,**/bin,a/b/data", "reports/other.txt")]
    [Arguments(".devenv,a/b/bin,a/b/data,stale/bin", "reports")]
    [Arguments(".devenv,reports/**,**/bin", "a/b/data")]
    [Arguments(".devenv,reports/**,a/b/data,stale/bin", "a/b/bin")]
    [Arguments(".devenv,reports/**,a/b/bin,a/b/data", "stale")]
    public async Task Only_ignored_entries_matching_the_declaration_are_omitted_without_proof(string declared, string refused)
    {
        var root = Directory.CreateTempSubdirectory("ignored-omissions-facts").FullName;
        try
        {
            var project = await CreateRepositoryAsync(root);
            var workspaces = new ReferenceWorkspaces();
            var omissions = IgnoredOmissions.From(declared.Split(','), root);
            var prepared = workspaces.Prepare([root], null, [project], omissions);
            if (prepared.IsFailed(out var failed, out var layout))
            {
                Assert.Fail(failed.Failure.Detail);
            }

            try
            {
                var failure = Read([], binlog => IgnoredInputs.Check(layout!, binlog, Path.Combine(layout!.Scratch, "output")));

                if (refused.Length == 0)
                {
                    await Assert.That(failure).IsNull();
                }
                else
                {
                    await Assert.That(failure!.Detail).Contains($"'{refused.Replace('/', Path.DirectorySeparatorChar)}");
                    await Assert.That(failure.Detail).Contains("--omit-ignored");
                }
            }
            finally
            {
                workspaces.Remove(layout!);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>空か絶対 path の glob を構文の誤りとして拒むこと</summary>
    /// <param name="pattern">誤った glob</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("")]
    [Arguments("  ")]
    [Arguments("/repo/.devenv")]
    public async Task An_empty_or_absolute_pattern_is_rejected(string pattern)
    {
        await Assert.That(IgnoredOmissions.Problem([".devenv", pattern])).IsNotNull();
        var error = Assert.Throws<ArgumentException>(() => IgnoredOmissions.From([pattern], Path.GetTempPath()));
        await Assert.That(error.Message).Contains("--omit-ignored");
    }

    /// <summary>相対の glob の列を誤りとしないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Relative_patterns_are_accepted()
    {
        await Assert.That(IgnoredOmissions.Problem([".devenv", "**/bin", "../shared/obj"])).IsNull();
    }

    /// <summary>無視対象を持つ Git の作業木の作成</summary>
    /// <param name="root">空の作業木の root</param>
    /// <returns>作業木の中の project の絶対 path</returns>
    private static async Task<string> CreateRepositoryAsync(string root)
    {
        await GitAsync(root, "init", "-q");
        await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), ".devenv/\nreports/\nbin/\ndata/\n");
        var project = Path.Combine(root, "Target", "Target.csproj");
        foreach (var file in Files.Select(relative => Path.Combine(root, relative)).Append(project))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "x");
        }

        return project;
    }

    /// <summary>作業木での git の実行。失敗したら例外</summary>
    /// <param name="root">作業木の root</param>
    /// <param name="arguments">git の引数</param>
    /// <returns>実行の完了</returns>
    private static async Task GitAsync(string root, params string[] arguments)
    {
        var start = GitLocator.StartInfo(root);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await output;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(await error);
        }
    }
}
