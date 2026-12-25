using Mutation.Infrastructure.Git;
using System.Diagnostics;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class ChangedLinesGateFacts
{
    /// <summary>このテストが作った一時 git repository</summary>
    private readonly List<TempRepository> repositories = [];

    /// <summary>空の一時 git repository の作成</summary>
    /// <returns>テストの終わりに片付ける repository</returns>
    private async Task<TempRepository> CreateRepositoryAsync()
    {
        var repo = new TempRepository();
        repositories.Add(repo);
        await repo.InitializeAsync();
        return repo;
    }

    /// <summary>テストの結果による一時 git repository の片付け</summary>
    /// <param name="ended">終わったテスト</param>
    [After(Test)]
    public void FinishRepositories(TestContext ended)
    {
        var roots = repositories.Select(repo => repo.Root);
        if (ended.Execution.Result is not { State: TestState.Passed })
        {
            ended.Output.WriteLine($"失敗したテストの作業先を残した: {string.Join(' ', roots)}");
            return;
        }

        foreach (var root in roots)
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>テストごとに作る一時 git repository</summary>
    /// <remarks>合格したテストの分だけを終わりに消す。並走の負荷でだけ起きる失敗は走らせ直すと消えるので、失敗したテストの binlog と報告は残す</remarks>
    private sealed class TempRepository
    {
        /// <summary>repository の root の絶対 path</summary>
        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"mutation-tests-{Guid.NewGuid():N}");

        /// <summary>root の作成と空の repository としての初期化</summary>
        public async Task InitializeAsync()
        {
            Directory.CreateDirectory(Root);
            await GitAsync("init", "-q");
        }

        /// <summary>Killed の変異を検出したことにするテスト名</summary>
        private static readonly string[] KillerTests = ["Suite.Test"];

        /// <summary>未分析として報告するテスト file</summary>
        private static readonly string[] ChangedTestPaths = ["tests/ATests.cs"];

        /// <summary>root からの相対 path の絶対化</summary>
        public string PathOf(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

        /// <summary>root からの相対 path へのファイルの書き込み</summary>
        public async Task WriteAsync(string relative, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(relative))!);
            await File.WriteAllTextAsync(PathOf(relative), content);
        }

        /// <summary>作業木の全体を hook を起こさない commit-tree で commit した、その commit の id</summary>
        public async Task<string> CommitAllAsync()
        {
            await GitAsync("add", "-A");
            var tree = (await GitAsync("write-tree")).Trim();
            return (await GitAsync("commit-tree", "-m", "base", tree)).Trim();
        }

        /// <summary>index に載ったファイルの `git mv` による移動</summary>
        public async Task MoveAsync(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(to))!);
            await GitAsync("mv", from, to);
        }

        /// <summary>参照の commit への付け替え。無ければ作る</summary>
        public async Task SetRefAsync(string reference, string commit) => await GitAsync("update-ref", reference, commit);

        /// <summary>参照の削除</summary>
        public async Task DeleteRefAsync(string reference) => await GitAsync("update-ref", "-d", reference);

        /// <summary>root を projectRoot にした互換 schema の報告の書き込みと、その path</summary>
        public Task<string> WriteReportAsync(params (string File, string Id, int Line, string Status)[] mutants) =>
            WriteRecordedAsync(null, mutants);

        /// <summary>`--since --changed-lines` の全対象が判定に至った走行が、テストの変更を未分析として残した報告の書き込みと、その path</summary>
        public Task<string> WriteReportLeavingTestsUnanalysedAsync(params (string File, string Id, int Line, string Status)[] mutants) =>
            WriteRecordedAsync(
                new
                {
                    state = "unjudged",
                    selection = new[]
                    {
                        new
                        {
                            target = "T",
                            unanalysed = new[] { new { relation = "test-changed", paths = ChangedTestPaths } },
                        },
                    },
                },
                mutants
            );

        /// <summary>run の欄があれば添えた、root を projectRoot にした互換 schema の報告の書き込みと、その path</summary>
        private async Task<string> WriteRecordedAsync(object? run, (string File, string Id, int Line, string Status)[] mutants)
        {
            var files = mutants
                .GroupBy(mutant => mutant.File)
                .ToDictionary(
                    group => group.Key,
                    group => new
                    {
                        language = "cs",
                        source = "",
                        mutants = group.Select(mutant => new
                        {
                            id = mutant.Id,
                            mutatorName = "LiteralMutator",
                            replacement = "x",
                            location = new
                            {
                                start = new { line = mutant.Line, column = 1 },
                                end = new { line = mutant.Line, column = 2 },
                            },
                            status = mutant.Status,
                            killedBy = mutant.Status == "Killed" ? KillerTests : [],
                        }).ToArray(),
                    }
                );
            var report = new Dictionary<string, object> { ["projectRoot"] = Root, ["files"] = files };
            if (run is not null)
            {
                report["run"] = run;
            }

            var path = PathOf("out/mutation-report.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(report));
            return path;
        }

        /// <summary>root での git の実行と標準出力。失敗したら例外</summary>
        private async Task<string> GitAsync(params string[] arguments)
        {
            var startInfo = GitLocator.StartInfo(Root);
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            startInfo.Environment["GIT_AUTHOR_NAME"] = "fixture";
            startInfo.Environment["GIT_AUTHOR_EMAIL"] = "fixture@example.invalid";
            startInfo.Environment["GIT_COMMITTER_NAME"] = "fixture";
            startInfo.Environment["GIT_COMMITTER_EMAIL"] = "fixture@example.invalid";

            using var process = Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? await output
                : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {await error}");
        }
    }
}
