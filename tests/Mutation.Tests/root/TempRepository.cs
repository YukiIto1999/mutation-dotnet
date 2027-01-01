using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class ChangedLinesGateFacts
{
    /// <summary>このテストが作った一時 git repository</summary>
    private readonly List<TempRepository> repositories = [];

    /// <summary>空の一時 git repository の作成</summary>
    /// <returns>テストの終わりに片付ける repository</returns>
    private TempRepository CreateRepository()
    {
        var repo = new TempRepository();
        repositories.Add(repo);
        repo.Initialize();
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
    /// <remarks>
    /// 終わりに消すのは合格したテストの分だけ
    /// 並走の負荷でだけ起きる失敗は走らせ直すと消えるので失敗したテストの binlog と報告は保存
    /// </remarks>
    private sealed class TempRepository
    {
        /// <summary>repository の root の絶対 path</summary>
        public string Root { get; } =
            Path.Combine(Path.GetTempPath(), $"mutation-tests-{Guid.NewGuid():N}");

        /// <summary>root の作成と空の repository としての初期化</summary>
        public void Initialize()
        {
            Directory.CreateDirectory(Root);
            Git("init", "-q");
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

        /// <summary>作業木の全体を hook を起こさない commit-tree で commit したときの commit の id</summary>
        public string CommitAll()
        {
            Git("add", "-A");
            return Git("commit-tree", "-m", "base", Git("write-tree").Trim()).Trim();
        }

        /// <summary>index に載ったファイルの `git mv` による移動</summary>
        public void Move(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(to))!);
            Git("mv", from, to);
        }

        /// <summary>参照の commit への付け替え(無ければ作成)</summary>
        public void SetRef(string reference, string commit) => Git("update-ref", reference, commit);

        /// <summary>参照の削除</summary>
        public void DeleteRef(string reference) => Git("update-ref", "-d", reference);

        /// <summary>root を projectRoot にした互換 schema の報告の書き込みとその path</summary>
        public Task<string> WriteReportAsync(
            params (string File, string Id, int Line, string Status)[] mutants
        ) => WriteRecordedAsync(null, mutants);

        /// <summary>`--since --changed-lines` の全対象が判定に至った走行がテストの変更を未分析として残した報告の書き込みとその path</summary>
        public Task<string> WriteReportLeavingTestsUnanalysedAsync(
            params (string File, string Id, int Line, string Status)[] mutants
        ) =>
            WriteRecordedAsync(
                new
                {
                    state = "unjudged",
                    selection = new[]
                    {
                        new
                        {
                            target = "T",
                            unanalysed = new[]
                            {
                                new { relation = "test-changed", paths = ChangedTestPaths },
                            },
                        },
                    },
                },
                mutants
            );

        /// <summary>root を projectRoot にし run の欄があれば添えた互換 schema の報告の書き込みとその path</summary>
        private async Task<string> WriteRecordedAsync(
            object? run,
            (string File, string Id, int Line, string Status)[] mutants
        )
        {
            var files = mutants
                .GroupBy(mutant => mutant.File)
                .ToDictionary(
                    group => group.Key,
                    group => new
                    {
                        language = "cs",
                        source = "",
                        mutants = group
                            .Select(mutant => new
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
                            })
                            .ToArray(),
                    }
                );
            var report = new Dictionary<string, object>
            {
                ["projectRoot"] = Root,
                ["files"] = files,
            };
            if (run is not null)
            {
                report["run"] = run;
            }

            var path = PathOf("out/mutation-report.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(report));
            return path;
        }

        /// <summary>root での git の実行と標準出力(失敗したら例外)</summary>
        private string Git(params string[] arguments) => FixtureGit.Run(Root, arguments);
    }
}
