using Mutation.Domain;
using Mutation.Infrastructure.Dotnet;
using Mutation.Infrastructure.Processes;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>TRX 拡張を参照しない MTP のテスト実行体の、server mode の子 process による native 実行の検査</summary>
public sealed class PlatformTestRunsFacts
{
    /// <summary>TRX 拡張を持たない TUnit.Engine だけのテスト project</summary>
    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <OutputType>Exe</OutputType>
            <Nullable>enable</Nullable>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="TUnit.Engine" Version="1.53.0" />
          </ItemGroup>
        </Project>
        """;

    /// <summary>成功と失敗のテストを一件ずつ持つ source</summary>
    private const string Tests = """
        namespace Fixture;

        public sealed class Pair
        {
            [TUnit.Core.Test]
            public void Passes()
            {
            }

            [TUnit.Core.Test]
            public void Fails() => throw new System.InvalidOperationException("期待した失敗");
        }
        """;

    /// <summary>TRX 拡張が無くても、全件の実行と UID を選んだ実行の結果を UID で受け、失敗したテストを失敗と分類すること</summary>
    [Test, Category(Tiers.Medium)]
    public async Task Server_mode_reports_results_by_uid_without_trx_extension()
    {
        var root = Directory.CreateTempSubdirectory("platform-test-runs-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Fixture.csproj"), Project);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Pair.cs"), Tests);
            var build = await ChildProcesses.RunDotnetAsync(
                [
                    "build",
                    "-c",
                    "Release",
                    "-nologo",
                    "-v",
                    "q",
                    "-o",
                    Path.Combine(root.FullName, "out"),
                ],
                root.FullName,
                new RunLimits(Patience.Limit),
                CancellationToken.None
            );
            await Assert.That(build.ExitCode).IsEqualTo(0);
            var launch = new NativeTestLaunch(
                NativeRunner.TestingPlatformApplication,
                Path.Combine(root.FullName, "Fixture.csproj"),
                Path.Combine(root.FullName, "out", "Fixture.dll"),
                "Release"
            );
            var runs = new NativeTestRuns();

            var all = await runs.RunAsync(
                launch,
                [],
                Path.Combine(root.FullName, "all"),
                null,
                new RunLimits(Patience.Limit),
                CancellationToken.None
            );
            await Assert.That(all.Completion).IsTypeOf<NativeTestCompletion.TestsFailed>();
            await Assert.That(all.Results.Count).IsEqualTo(2);
            var passed = all.Results.Single(result => result.Outcome == NativeTestOutcome.Passed);
            var failed = all.Results.Single(result => result.Outcome == NativeTestOutcome.Failed);
            await Assert.That(passed.TestId).Contains("Passes");
            await Assert.That(failed.TestId).Contains("Fails");

            var selected = await runs.RunAsync(
                launch,
                [passed.TestId],
                Path.Combine(root.FullName, "one"),
                null,
                new RunLimits(Patience.Limit),
                CancellationToken.None
            );
            await Assert.That(selected.Completion).IsTypeOf<NativeTestCompletion.Passed>();
            await Assert
                .That(selected.Results.Select(result => result.TestId))
                .IsEquivalentTo([passed.TestId]);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
