using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using Mutation.Infrastructure.Processes;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>作業領域での通常の `dotnet build` と、binlog と MSBuild の評価による対象とテストの特定</summary>
/// <remarks>警告の扱いを含む project の build 設定を変えずに元と変異を同じ条件で比較</remarks>
public sealed partial class ReferenceBuilds : IReferenceBuilds
{
    /// <inheritdoc />
    public async Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string? control,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var binlog = Path.Combine(evidenceDirectory, "build.binlog");
        if (
            await CompileAsync(projects, evidenceDirectory, binlog, control, timeout, cancellation)
                .ConfigureAwait(false) is
            { } failed
        )
        {
            return Result.Failed(failed);
        }

        if (BinlogCompilations.Read(binlog).IsFailed(out var unreadable, out var build))
        {
            return Result.Failed(new ReferenceFailure("locate", unreadable.Failure.ToString()));
        }
        if (
            TargetSelection
                .Select(build.Compilations, build.Frameworks, projects)
                .IsFailed(out var failure, out var pair)
        )
        {
            return Result.Failed(new ReferenceFailure("locate", failure.Failure.ToString()));
        }
        if (pair.Test.TestRunner is not { } runner)
        {
            return Result.Failed(
                new ReferenceFailure(
                    "locate",
                    $"{projects.TestProjectPath} は MSBuild の評価でテスト project ではない"
                )
            );
        }
        if (!File.Exists(pair.TestAssembly))
        {
            return Result.Failed(
                new ReferenceFailure(
                    "locate",
                    $"テスト assembly '{pair.TestAssembly}' が build の後に無い"
                )
            );
        }

        var launch = new NativeTestLaunch(
            runner,
            projects.TestProjectPath,
            pair.TestAssembly,
            projects.Configuration
        )
        {
            TargetFramework = projects.TargetFramework is null ? null : pair.Test.TargetFramework,
        };
        return Result.Succeeded(new ReferenceBuild(pair.Sut.Invocation, launch, binlog));
    }

    /// <inheritdoc />
    public Task<ReferenceFailure?> RebuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string control,
        TimeSpan timeout,
        CancellationToken cancellation
    ) =>
        CompileAsync(
            projects,
            evidenceDirectory,
            Path.Combine(evidenceDirectory, "build.binlog"),
            control,
            timeout,
            cancellation
        );

    /// <summary>テスト project の build と、失敗の段階の分類</summary>
    private static async Task<ReferenceFailure?> CompileAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string binlog,
        string? control,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(evidenceDirectory);
        File.Delete(binlog);
        var directory = Path.GetDirectoryName(projects.TestProjectPath)!;
        var entry = projects.TargetFramework is null
            ? projects.TestProjectPath
            : await BuildEntries.WriteAsync([projects], evidenceDirectory).ConfigureAwait(false);
        var exit = await ChildProcesses
            .RunDotnetAsync(
                BuildArguments(entry, projects.Configuration, binlog),
                directory,
                new RunLimits(timeout),
                cancellation
            )
            .ConfigureAwait(false);
        var rejected = exit is { ExitCode: 1, Overrun: null, Cancelled: false };
        var unattributed = rejected
            ? ReferenceCompilerErrors.Unattributable(binlog, control)
            : null;
        var stage =
            rejected && unattributed is null
                ? IReferenceBuilds.BuildStage
                : IReferenceBuilds.InfrastructureStage;
        return Failure(exit, stage, unattributed);
    }

    /// <summary>選んだ build 入口を build server を残さず実行する引数</summary>
    /// <param name="entry">テスト project または framework を選ぶ traversal project</param>
    /// <param name="configuration">ビルド構成</param>
    /// <param name="binlog">binlog の path</param>
    /// <returns>dotnet へ渡す引数</returns>
    private static string[] BuildArguments(string entry, string configuration, string binlog) =>
        [
            "build",
            entry,
            "-c",
            configuration,
            $"-bl:{binlog}",
            "--nologo",
            "-v:q",
            "--disable-build-servers",
            "-nodeReuse:false",
        ];

    /// <summary>子 process の終わり方の失敗への写像。正常に終われば不在</summary>
    /// <param name="exit">build の子 process の終わり方</param>
    /// <param name="stage">失敗の段階の名前</param>
    /// <param name="unattributed">非零終了を source の拒否に帰属できなかった理由。帰属できたか判定していなければ不在</param>
    private static ReferenceFailure? Failure(ChildExit exit, string stage, string? unattributed) =>
        exit switch
        {
            { Cancelled: true } => new ReferenceFailure("cancelled", "取り消しを受けて止めた"),
            { Overrun: not null } => new ReferenceFailure(
                IReferenceBuilds.InfrastructureTimeoutStage,
                $"期限を超えて止めた: {exit.OutputTail}"
            ),
            { StartFailure: { } reason } => new ReferenceFailure($"{stage}-start", reason),
            { ExitCode: 0 } => null,
            _ when unattributed is not null => new ReferenceFailure(
                stage,
                $"{unattributed}。終了コード {exit.ExitCode}: {exit.OutputTail}"
            ),
            _ => new ReferenceFailure(stage, $"終了コード {exit.ExitCode}: {exit.OutputTail}"),
        };
}
