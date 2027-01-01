using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>配備先に重ねる対象と CLR が読み込む引数の順の検査</summary>
public sealed class WorkerProcessStartFacts
{
    private static readonly WorkerLaunchPlan Launch = new(
        new WorkerHost("/host/dotnet", "/app/worker.dll"),
        "/tests/Suite.dll",
        "/work/new target",
        "Calc",
        "/work/results",
        null
    )
    {
        Strict = true,
        TestRunner = NativeRunner.TestingPlatformApplication,
    };

    /// <summary>配備先には DLL に加えて両方にある場合だけ PDB も重ねてテストの依存関係と CLR 設定で worker を起動すること</summary>
    [Test]
    [Arguments(true, true, true)]
    [Arguments(true, false, false)]
    [Arguments(false, true, false)]
    [Arguments(false, false, false)]
    public async Task The_mount_overlays_only_matching_deployment_files(
        bool mutated,
        bool deployed,
        bool bindSymbols
    )
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        if (mutated)
            files.Add("/work/new target/Calc.pdb");
        if (deployed)
            files.Add("/tests/Calc.pdb");
        string[] symbols = bindSymbols
            ? ["--ro-bind", "/work/new target/Calc.pdb", "/tests/Calc.pdb"]
            : [];

        var start = WorkerClient.StartInfo(Launch, "/bin/bwrap", "/run/w", null, files.Contains);

        await Assert.That(start.FileName).IsEqualTo("/bin/bwrap");
        await Assert
            .That(start.ArgumentList)
            .IsEquivalentTo(
                [
                    "--die-with-parent",
                    "--bind",
                    "/",
                    "/",
                    "--dev-bind",
                    "/dev",
                    "/dev",
                    "--ro-bind",
                    "/work/new target/Calc.dll",
                    "/tests/Calc.dll",
                    .. symbols,
                    "--",
                    "/host/dotnet",
                    "exec",
                    "--runtimeconfig",
                    "/tests/Suite.runtimeconfig.json",
                    "--depsfile",
                    "/tests/Suite.deps.json",
                    "/app/worker.dll",
                    "--test-deployment",
                    "--channel",
                    "/run/w",
                    "--results-directory",
                    "/work/results",
                ],
                CollectionOrdering.Matching
            );
    }

    /// <summary>マウントを使わない MTP はテストの CLR 設定だけを使い worker の依存関係を保つこと</summary>
    [Test]
    public async Task An_unmounted_platform_worker_keeps_its_own_dependencies()
    {
        var start = WorkerClient.StartInfo(Launch, null, "/run/w", null, _ => false);

        await Assert.That(start.FileName).IsEqualTo("/host/dotnet");
        await Assert
            .That(start.ArgumentList)
            .IsEquivalentTo(
                [
                    "exec",
                    "--runtimeconfig",
                    "/tests/Suite.runtimeconfig.json",
                    "/app/worker.dll",
                    "--channel",
                    "/run/w",
                    "--results-directory",
                    "/work/results",
                ],
                CollectionOrdering.Matching
            );
    }

    /// <summary>相対 path の bwrap は PATH から実行せず直す環境変数と絶対 path の条件を伝えること</summary>
    [Test]
    public async Task A_relative_mount_is_rejected_before_starting_the_worker()
    {
        var launch = Launch with { Host = Launch.Host with { TestDeploymentMount = "bin/bwrap" } };
        var error = await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            using var client = await WorkerClient
                .StartAsync(launch)
                .AsTask()
                .WaitAsync(Patience.Limit);
        });

        await Assert.That(error?.Message).Contains("MUTATION_MTP_BWRAP");
        await Assert.That(error?.Message).Contains("絶対 path");
    }
}
