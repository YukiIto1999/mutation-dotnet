using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>実際の solution を構成と target framework ごとに評価して組を選ぶ検査</summary>
public sealed class SolutionTargetsEvaluationFacts
{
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
}
