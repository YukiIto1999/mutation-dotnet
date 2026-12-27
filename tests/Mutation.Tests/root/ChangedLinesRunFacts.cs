using Mutation.Application;
using Mutation.Composition;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class ChangedLinesGateFacts
{
    /// <summary>競合で未判定の変異が残る全量の実行を走らせ直す上限の回数</summary>
    private const int ContentionPatience = 5;

    /// <summary>変更行を生成で選ぶ場合もファイル単位の既定と報告の判定を保つこと</summary>
    [Test, Category(Tiers.Medium)]
    public async Task Run_generates_only_changed_line_mutants_and_retains_the_gate()
    {
        var repo = CreateRepository();
        var baseRef = await CommitFixtureAsync(repo);
        var options = new RunRequest(
            [FixtureTarget(repo)],
            new MutationSelection([], baseRef, true, [], []),
            new ExecutionSettings(2, false, false, false),
            repo.PathOf("out/lines"),
            true
        );
        var result = await RunAsync(options);
        await Assert.That(result.Failures).IsEmpty();
        await Assert
            .That(result.Completed.Single().Mutants.Select(m => m.Span.Line).ToArray())
            .IsEquivalentTo([11]);
        var judged = BuildCore
            .Create()
            .ChangedLines.Execute(repo.PathOf("out/lines/reports/mutation-report.json"), baseRef);
        await Assert.That(judged.IsFailed(out _, out var verdicts)).IsFalse();
        await Assert.That(verdicts!.Undetected.Count).IsEqualTo(1);

        var fileResult = await RunAsync(
            options with
            {
                Selection = options.Selection with { ChangedLinesOnly = false },
            }
        );
        await Assert.That(fileResult.Failures).IsEmpty();
        await Assert
            .That(fileResult.Completed.Single().Mutants.Any(m => m.Span.Line == 9))
            .IsTrue();

        var missingResult = await RunAsync(
            options with
            {
                Selection = options.Selection with { SinceRef = null },
                OutputDirectory = repo.PathOf("out/missing-base"),
            }
        );
        await Assert
            .That(missingResult.Failures.Single().Failure is PipelineFailure.SinceUnavailable)
            .IsTrue();
        await Assert
            .That(
                ((PipelineFailure.SinceUnavailable)missingResult.Failures.Single().Failure).Reason
            )
            .Contains("--since");
    }

    /// <summary>`--with-baseline` の差分運用が、同じ名前の基点の移動と消失を解き直し、前回の結果を流用しないこと</summary>
    [Test, Category(Tiers.Medium)]
    public async Task Baseline_run_resolves_a_moved_or_deleted_base_again()
    {
        var repo = CreateRepository();
        const string upstream = "refs/remotes/origin/main";
        repo.SetRef(upstream, await CommitFixtureAsync(repo));
        var options = new RunRequest(
            [FixtureTarget(repo)],
            new MutationSelection([], "origin/main", true, [], []),
            new ExecutionSettings(2, false, false, false),
            repo.PathOf("out/lines"),
            true
        );
        var first = await RunAsync(options);
        await Assert
            .That(first.Completed.Single().Mutants.Select(m => m.Span.Line).ToArray())
            .IsEquivalentTo([11]);

        repo.SetRef(upstream, repo.CommitAll());
        var moved = await RunAsync(options);
        await Assert.That(moved.Completed.Single().Mutants).IsEmpty();

        repo.DeleteRef(upstream);
        var deleted = await RunAsync(options);
        await Assert.That(deleted.Completed).IsEmpty();
        await Assert
            .That(deleted.Failures.Single().Failure is PipelineFailure.SinceUnavailable)
            .IsTrue();
    }

    /// <summary>同じ出力先での差分運用の実行が全量の実行の保存を上書きせず、次の全量の review の実行が前回の結果を再利用すること</summary>
    [Test, Category(Tiers.Medium)]
    public async Task Since_runs_keep_the_whole_run_snapshot_reusable()
    {
        var repo = CreateRepository();
        var baseRef = await CommitFixtureAsync(repo);
        var whole = new RunRequest(
            [FixtureTarget(repo)],
            new MutationSelection([], null, false, [], []),
            new ExecutionSettings(2, false, false, false, VerificationMode.Review),
            repo.PathOf("out/shared"),
            true
        );
        var first = await RunAsync(whole);
        // 機が混んで変異のない対照の実行が予算に収まらないと、競合で未判定の変異が残り、その保存は完全一致の再利用に使えない (製品の設計)
        // 再利用を確かめる前提として、判定を継承しながら同じ全量の実行を、競合で未判定の変異が無くなるまで続ける
        for (var attempt = 0; Contended(first) > 0 && attempt < ContentionPatience; attempt++)
        {
            first = await RunAsync(whole);
        }

        await Assert.That(first.Failures).IsEmpty();
        await Assert
            .That(first.Completed.Single().Verdicts.Values.OfType<MutantVerdict.Unjudged>())
            .IsEmpty();
        await RunAsync(whole with { Selection = whole.Selection with { SinceRef = baseRef } });
        await RunAsync(
            whole with
            {
                Selection = whole.Selection with { SinceRef = baseRef, ChangedLinesOnly = true },
            }
        );

        var progress = new List<RunProgress>();
        var last = await RunAsync(whole, progress.Add);

        await Assert.That(progress.OfType<RunProgress.SnapshotMatched>().Count()).IsEqualTo(1);
        await Assert
            .That(last.Completed.Single().Mutants.Count)
            .IsEqualTo(first.Completed.Single().Mutants.Count);
    }

    /// <summary>検証フィクスチャを書いて commit し、生存する 11 行目だけを作業木で書き換えた、その commit の id</summary>
    private static async Task<string> CommitFixtureAsync(TempRepository repo)
    {
        await WriteFixtureAsync(repo);
        var baseRef = repo.CommitAll();
        var calculator = repo.PathOf("src/Fixture.Target/Calculator.cs");
        var source = await File.ReadAllLinesAsync(calculator);
        source[10] += " // changed";
        await File.WriteAllLinesAsync(calculator, source);
        return baseRef;
    }

    /// <summary>検証フィクスチャと .gitignore の作業木への書き込み。commit はしない</summary>
    private static async Task WriteFixtureAsync(TempRepository repo)
    {
        var fixture = FixturePath();
        foreach (
            var relative in new[]
            {
                "Directory.Build.props",
                "Fixture.Target/Fixture.Target.csproj",
                "Fixture.Target/Calculator.cs",
                "Fixture.Target/Configured.cs",
                "Fixture.Target.Tests/Fixture.Target.Tests.csproj",
                "Fixture.Target.Tests/CalculatorTests.cs",
            }
        )
        {
            await repo.WriteAsync(
                Path.Combine("src", relative),
                await File.ReadAllTextAsync(Path.Combine(fixture, relative))
            );
        }

        await repo.WriteAsync(".gitignore", "bin/\nobj/\nout/\n");
    }

    /// <summary>競合で未判定になった変異の件数</summary>
    private static int Contended(MutationRunResult result) =>
        result.Completed.Sum(target =>
            target.Verdicts.Values.Count(verdict =>
                verdict is MutantVerdict.Unjudged { Cause: UnjudgedCause.ContendedTimeout }
            )
        );

    /// <summary>一時 repository に書いた検証フィクスチャの対象とテストの project</summary>
    private static TargetProjects FixtureTarget(TempRepository repo) =>
        new(
            repo.PathOf("src/Fixture.Target/Fixture.Target.csproj"),
            repo.PathOf("src/Fixture.Target.Tests/Fixture.Target.Tests.csproj"),
            "Debug"
        );

    /// <summary>組み立て済みの経路での一回の実行と、成功したときの確定結果</summary>
    private static async Task<MutationRunResult> RunAsync(
        RunRequest options,
        Action<RunProgress>? progress = null
    )
    {
        var run = await BuildCore.Create().Run.ExecuteAsync(options, progress ?? (_ => { }));
        await Assert.That(run.IsFailed(out _, out var result)).IsFalse();
        return result!;
    }

    /// <summary>変異検査の source fixture の directory</summary>
    private static string FixturePath()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Mutation.slnx")))
        {
            root =
                Path.GetDirectoryName(root)
                ?? throw new InvalidOperationException("repo root が見つからない");
        }

        return Path.Combine(root, "tests/e2e/medium/verification");
    }
}
