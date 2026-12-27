using Mutation.Application;
using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>一回の走行に並べた対象の、置き場と報告での名前と、成り立たない組み合わせの拒否の検査</summary>
public sealed class RunTargetsFacts
{
    /// <summary>対象が一件なら、target framework を指定しても名前は対象 project の file 名のままであること</summary>
    [Test]
    public async Task A_single_target_keeps_the_project_name()
    {
        var names = await CompletedNamesAsync([Target("Calc", "Calc.Tests", "net9.0")]);

        await Assert.That(names).IsEquivalentTo(["Calc"]);
    }

    /// <summary>同じ対象とテストを target framework ごとに並べると、名前と中間物の置き場が target framework で分かれること</summary>
    [Test]
    public async Task Frameworks_of_one_pair_get_separate_names_and_directories()
    {
        var pipeline = new FakePipeline("Calc", "Calc");
        var request = pipeline.Request() with
        {
            Targets =
            [
                Target("Calc", "Calc.Tests", "net9.0"),
                Target("Calc", "Calc.Tests", "net10.0"),
            ],
        };

        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);

        await Assert.That(run.IsFailed(out _, out var result)).IsFalse();
        await Assert
            .That(result!.Completed.Select(target => target.Name).ToArray())
            .IsEquivalentTo(["Calc@net9.0", "Calc@net10.0"]);
        var directories = pipeline
            .Launches.Select(launch => launch.MutatedDirectory)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(directories.Length).IsEqualTo(2);
    }

    /// <summary>同じ対象を別のテスト project と組むと、名前がテスト project の file 名で分かれ、並べた順の連番に頼らないこと</summary>
    [Test]
    public async Task Test_projects_of_one_target_are_named_by_the_test_project()
    {
        var names = await CompletedNamesAsync([
            Target("Calc", "Calc.Unit", null),
            Target("Calc", "Calc.Integration", null),
        ]);

        await Assert.That(names).IsEquivalentTo(["Calc@Calc.Unit", "Calc@Calc.Integration"]);
    }

    /// <summary>同じ compile の対象を別のテスト project で検査した結果は、テスト project の file 名を除いた組の名前の一つの結果に束ねること</summary>
    [Test]
    public async Task Suites_of_one_compiled_target_are_merged_under_the_target_name()
    {
        var subject = new CscInvocation("/work/Calc/Calc.csproj", [], "obj/Calc.dll");

        var names = await CompletedNamesAsync(
            [Target("Calc", "Calc.Unit", null), Target("Calc", "Calc.Integration", null)],
            subject
        );

        await Assert.That(names).IsEquivalentTo(["Calc"]);
    }

    /// <summary>名前がそれでも重なる対象は、並べた順の 2 からの連番で分け、同じ変異を検査する suite の組にはその後の名前を付けること</summary>
    [Test]
    public async Task Remaining_collisions_are_numbered_in_order_and_suite_groups_get_their_own_names()
    {
        TargetProjects[] targets =
        [
            At("/a", "/a", "Calc.Tests"),
            At("/a", "/b", "Calc.Tests"),
            At("/b", "/c", "Calc.Tests"),
            At("/b", "/d", "Calc.Tests"),
            At("/c", "/e", "Calc.Tests"),
        ];

        await Assert
            .That(string.Join(' ', RunTargets.Names(targets)))
            .IsEqualTo("Calc Calc-2 Calc-3 Calc-4 Calc-5");
        await Assert
            .That(
                string.Join(
                    ' ',
                    RunTargets
                        .Groups(targets)
                        .Select(group => $"{group.Name}:{string.Join(',', group.Members)}")
                )
            )
            .IsEqualTo("Calc-6:0,1 Calc-7:2,3");

        static TargetProjects At(string root, string testRoot, string tests) =>
            new($"{root}/Calc.csproj", $"{testRoot}/{tests}.csproj", "Debug", null);
    }

    /// <summary>build 構成が混在する指定を、最初の構成で build せずに準備の前に拒否すること</summary>
    [Test]
    public async Task Mixed_configurations_are_rejected_before_the_build()
    {
        var pipeline = new FakePipeline("A", "B");
        var request = pipeline.Request() with
        {
            Targets =
            [
                Target("A", "A.Tests", null),
                Target("B", "B.Tests", null) with
                {
                    Configuration = "Release",
                },
            ],
        };

        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);

        await Assert
            .That(
                run.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.TargetsConflict
            )
            .IsTrue();
        await Assert.That(pipeline.Prepared).IsEmpty();
    }

    /// <summary>同じ対象とテストと target framework の組の重複を、二度検査せずに拒否すること</summary>
    /// <param name="first">先の対象の target framework</param>
    /// <param name="second">後の対象の target framework</param>
    /// <param name="shown">拒否の理由に示す target framework</param>
    [Test]
    [Arguments("net9.0", "NET9.0", "net9.0")]
    [Arguments(null, null, "未指定")]
    public async Task A_duplicated_target_is_rejected(string? first, string? second, string shown)
    {
        var pipeline = new FakePipeline("Calc", "Calc");
        var request = pipeline.Request() with
        {
            Targets = [Target("Calc", "Calc.Tests", first), Target("Calc", "Calc.Tests", second)],
        };

        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);

        await Assert
            .That(
                run.IsFailed(out var failed, out _)
                && failed.Failure is PipelineFailure.TargetsConflict { Reason: var reason }
                    ? reason
                    : null
            )
            .Contains($", {shown})");
        await Assert.That(pipeline.Prepared).IsEmpty();
    }

    /// <summary>path や MSBuild の property に影響する framework を build 前に拒否する検査</summary>
    /// <param name="framework">拒否する framework 名</param>
    [Test]
    [Arguments("../net9.0")]
    [Arguments("net9.0\\escape")]
    [Arguments("net9.0\n")]
    [Arguments("net9.0;TargetFramework=net10.0")]
    [Arguments("-p:TargetFramework=net10.0")]
    [Arguments("net9.0%3BIdentity=x")]
    public async Task Unsafe_framework_names_are_rejected_before_the_build(string framework)
    {
        var pipeline = new FakePipeline("Calc");
        var request = pipeline.Request() with
        {
            Targets = [Target("Calc", "Calc.Tests", framework)],
        };

        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);

        await Assert
            .That(
                run.IsFailed(out var failed, out _)
                    && failed.Failure is PipelineFailure.TargetsConflict
            )
            .IsTrue();
        await Assert.That(pipeline.Prepared).IsEmpty();
    }

    /// <summary>指定の対象を全て判定まで通した走行の、対象の名前の列</summary>
    /// <param name="targets">対象とテストの project の指定の列</param>
    /// <param name="subject">全対象の準備が持つ対象の compile。不在なら compile が分からない対象</param>
    private static async Task<string[]> CompletedNamesAsync(
        TargetProjects[] targets,
        CscInvocation? subject = null
    )
    {
        var pipeline = new FakePipeline([
            .. targets.Select(target => Path.GetFileNameWithoutExtension(target.ProjectPath)),
        ])
        {
            Subject = subject,
        };
        var request = pipeline.Request() with { Targets = targets };
        var run = await pipeline.Workflow.ExecuteAsync(request, _ => { }, CancellationToken.None);
        return run.IsFailed(out var failed, out var result)
            ? [$"failed: {failed.Failure}"]
            : [.. result.Completed.Select(target => target.Name)];
    }

    /// <summary>対象とテストの project の file 名と target framework からの指定</summary>
    private static TargetProjects Target(string project, string testProject, string? framework) =>
        new(
            $"/work/{project}/{project}.csproj",
            $"/work/{testProject}/{testProject}.csproj",
            "Debug",
            framework
        );
}
