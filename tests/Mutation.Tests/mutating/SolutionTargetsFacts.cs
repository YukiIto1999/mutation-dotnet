using System.Text.Json;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>solution の評価から変異の対象とテストの組を選ぶ規則の検査</summary>
public sealed class SolutionTargetsFacts
{
    /// <summary>テストが直接参照する solution 内の非テストだけを組にし、テストの補助にテストの印があれば対象にしないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Tests_pair_with_the_production_projects_they_reference_directly()
    {
        await Assert
            .That(
                Pairs([
                    Project("/s/Core.csproj", isTest: false, At("net10.0")),
                    Project("/s/App.csproj", isTest: false, At("net10.0", "/s/Core.csproj")),
                    Project("/s/Testing.csproj", isTest: true, At("net8.0")),
                    Project(
                        "/s/AppTests.csproj",
                        isTest: true,
                        At(
                            "net10.0",
                            "/s/App.csproj",
                            "/s/Testing.csproj",
                            "/outside/Shared.csproj",
                            "/s/App.csproj"
                        )
                    ),
                    Project(
                        "/s/CoreTests.csproj",
                        isTest: true,
                        At("net10.0", "/s/Core.csproj", "/s/App.csproj")
                    ),
                ])
            )
            .IsEqualTo("AppTests>App CoreTests>Core CoreTests>App");
    }

    /// <summary>参照する assembly を使わない project への参照は、変異の対象にしないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_reference_that_only_orders_the_build_is_not_a_target()
    {
        await Assert
            .That(
                Pairs([
                    Project("/s/Core.csproj", isTest: false, At("net10.0")),
                    Project("/s/Generator.csproj", isTest: false, At("netstandard2.0")),
                    Project(
                        "/s/Tests.csproj",
                        isTest: true,
                        At("net10.0", "/s/Core.csproj", "-/s/Generator.csproj")
                    ),
                ])
            )
            .IsEqualTo("Tests>Core");
    }

    /// <summary>target framework の一つだけがテストの印を持つ project もテストとし、solution 内の非テストを参照しないテストは target framework が決まらなくても失敗にしないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Tests_without_a_production_reference_need_no_framework()
    {
        var unmarked = At("netstandard2.0").Replace("?", "", StringComparison.Ordinal);

        await Assert
            .That(
                Pairs([
                    Project("/s/Core.csproj", isTest: false, At("net10.0")),
                    Project("/s/Testing.csproj", isTest: true, unmarked, At("net10.0")),
                    Project(
                        "/s/Tests.csproj",
                        isTest: true,
                        At("net10.0", "/s/Core.csproj", "/s/Testing.csproj")
                    ),
                ])
            )
            .IsEqualTo("Tests>Core");
    }

    /// <summary>指定した target framework のうちテスト project が持つものだけを、その評価の参照で検査すること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Each_test_project_is_checked_at_the_requested_frameworks_it_has()
    {
        EvaluatedProject[] projects =
        [
            Project("/s/Core.csproj", isTest: false, At("netstandard2.0")),
            Project("/s/Legacy.csproj", isTest: false, At("net8.0")),
            Project("/s/OldTests.csproj", isTest: true, At("net8.0", "/s/Core.csproj")),
            Project(
                "/s/Tests.csproj",
                isTest: true,
                At("net8.0", "/s/Core.csproj", "/s/Legacy.csproj"),
                At("net9.0", "/s/Core.csproj"),
                At("net10.0", "/s/Core.csproj")
            ),
        ];

        await Assert
            .That(Pairs(projects, "NET8.0", "net10.0"))
            .IsEqualTo(
                "OldTests>Core@net8.0 Tests>Core@net8.0 Tests>Legacy@net8.0 Tests>Core@net10.0"
            );
        await Assert
            .That(Pairs(projects, "net10.0"))
            .IsEqualTo("/s/OldTests.csproj lacks net10.0: net8.0");
        await Assert
            .That(Pairs(projects))
            .IsEqualTo("/s/Tests.csproj lacks a choice: net8.0,net9.0,net10.0");
    }

    /// <summary>実際の solution の、構成と target framework で決まるテストの印と参照を読むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    [Category(Tiers.Medium)]
    public async Task A_real_solution_is_evaluated_inside_each_framework_and_configuration()
    {
        var root = Directory.CreateTempSubdirectory("solution-targets-facts");
        try
        {
            var core = Path.Combine(root.FullName, "Core.csproj");
            var tests = Path.Combine(root.FullName, "Tests.csproj");
            var solution = Path.Combine(root.FullName, "All.slnx");
            await File.WriteAllTextAsync(
                solution,
                """<Solution><Project Path="Core.csproj" /><Project Path="Tests.csproj" /></Solution>"""
            );
            await File.WriteAllTextAsync(
                core,
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""
            );
            // 並びが一つの TargetFrameworks でも、外側の評価では印も参照も決まらない
            await File.WriteAllTextAsync(
                tests,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFrameworks>net10.0</TargetFrameworks></PropertyGroup>
                  <PropertyGroup Condition="'$(TargetFramework)' == 'net10.0'"><IsTestProject>true</IsTestProject></PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework)|$(Configuration)' == 'net10.0|Release'"><ProjectReference Include="Core.csproj" /></ItemGroup>
                </Project>
                """
            );

            var release = await SolutionTargets.ResolveAsync(
                solution,
                "Release",
                [],
                CancellationToken.None
            );
            var debug = await SolutionTargets.ResolveAsync(
                solution,
                "Debug",
                [],
                CancellationToken.None
            );

            await Assert.That(release.IsFailed(out _, out var targets)).IsFalse();
            await Assert
                .That(targets!)
                .IsEquivalentTo([new TargetProjects(core, tests, "Release")]);
            await Assert
                .That(
                    debug.IsFailed(out var failed, out _)
                        && failed.Failure is PipelineFailure.SolutionUnresolved
                )
                .IsTrue();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>選んだ組か、target framework を決められない理由の一行</summary>
    private static string Pairs(
        IReadOnlyList<EvaluatedProject> projects,
        params string[] frameworks
    )
    {
        if (
            SolutionTargets
                .Targets(projects, "Debug", frameworks)
                .IsFailed(out var failed, out var targets)
        )
        {
            var unresolved = (PipelineFailure.TargetFrameworkUnresolved)failed.Failure;
            return $"{unresolved.TestProjectPath} lacks {unresolved.Requested ?? "a choice"}: {string.Join(',', unresolved.Built)}";
        }

        return string.Join(
            ' ',
            targets.Select(target =>
                $"{Path.GetFileNameWithoutExtension(target.TestProjectPath)}>{Path.GetFileNameWithoutExtension(target.ProjectPath)}{(target.TargetFramework is { } framework ? $"@{framework}" : "")}"
            )
        );
    }

    /// <summary>project の評価。各評価の `?` をテストの印に置き換える</summary>
    private static EvaluatedProject Project(
        string path,
        bool isTest,
        params string[] evaluations
    ) =>
        new(
            path,
            [
                .. evaluations.Select(json => new ProjectEvaluation(
                    JsonElement.Parse(
                        json.Replace("?", isTest ? "True" : "", StringComparison.Ordinal)
                    ),
                    "ProjectReference"
                )),
            ]
        );

    /// <summary>target framework 一つの評価の JSON。`-` で始まる参照は assembly を使わない</summary>
    private static string At(string framework, params string[] references) =>
        $$"""
            {
              "Properties": { "TargetFramework": "{{framework}}", "TargetFrameworks": "", "IsTestProject": "?", "IsTestingPlatformApplication": "" },
              "Items": { "ProjectReference": [{{string.Join(',', references.Select(Reference))}}] }
            }
            """;

    /// <summary>参照一件の JSON</summary>
    private static string Reference(string path) =>
        path.StartsWith('-')
            ? $$"""{ "FullPath": "{{path[1..]}}", "ReferenceOutputAssembly": "False" }"""
            : $$"""{ "FullPath": "{{path}}" }""";
}
