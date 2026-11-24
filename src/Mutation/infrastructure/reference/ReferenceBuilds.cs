using System.Text.Json;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>作業領域での通常の `dotnet build` と、binlog と MSBuild の評価による対象とテストの特定</summary>
/// <remarks>警告の扱いを含む project の build 設定を変えずに元と変異を同じ条件で比較</remarks>
public sealed class ReferenceBuilds : IReferenceBuilds
{
    /// <summary>テスト project から読む MSBuild の property</summary>
    private static readonly string[] TestProperties =
    [
        "TargetPath",
        "TargetFramework",
        "TargetFrameworks",
        "IsTestingPlatformApplication",
        "IsTestProject",
    ];

    /// <inheritdoc />
    public async Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        Directory.CreateDirectory(evidenceDirectory);
        var binlog = Path.Combine(evidenceDirectory, "build.binlog");
        File.Delete(binlog);
        var directory = Path.GetDirectoryName(projects.TestProjectPath) ?? ".";
        var entry = projects.TargetFramework is null
            ? projects.TestProjectPath
            : await BuildEntries.WriteAsync([projects], evidenceDirectory).ConfigureAwait(false);
        var exit = await ChildProcesses
            .RunDotnetAsync(BuildArguments(entry, projects.Configuration, binlog), directory, timeout, cancellation)
            .ConfigureAwait(false);
        var stage = exit is { ExitCode: 1, TimedOut: false, Cancelled: false } && ReferenceCompilerErrors.RecordedIn(binlog)
            ? IReferenceBuilds.BuildStage
            : "build-infrastructure";
        if (Failure(exit, stage) is { } failed)
        {
            return Result.Failed(failed);
        }

        var located = Located(binlog, projects);
        if (located.IsFailed(out var unlocated, out var sut))
        {
            return unlocated;
        }

        var launch = await LaunchAsync(projects, directory, timeout, cancellation).ConfigureAwait(false);
        if (launch.IsFailed(out var unlaunched, out var found))
        {
            return unlaunched;
        }

        return Result.Succeeded(new ReferenceBuild(sut, found, binlog));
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

    /// <summary>binlog からの対象 project の csc 呼び出しの特定</summary>
    private static Result<CscInvocation, ReferenceFailure> Located(string binlog, TargetProjects projects)
    {
        var located = TargetLocation.Locate(binlog, projects);
        return located.IsFailed(out var failed, out var pair)
            ? Result.Failed(new ReferenceFailure("locate", failed.Failure.ToString()))
            : Result.Succeeded(pair.Sut);
    }

    /// <summary>MSBuild の評価からのテストの起動の特定。複数 TFM と非テスト project は拒む</summary>
    private static async Task<Result<NativeTestLaunch, ReferenceFailure>> LaunchAsync(
        TargetProjects projects,
        string directory,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var configuration = $"-p:Configuration={projects.Configuration}";
        var test = await PropertiesAsync(projects.TestProjectPath, [configuration], TestProperties, directory, timeout, cancellation)
            .ConfigureAwait(false);
        if (test.IsFailed(out var testFailure, out var values))
        {
            return testFailure;
        }

        var declared = Frameworks(values);
        var framework = declared is [var only] ? only : null;
        if (projects.TargetFramework is { } requested)
        {
            framework = Array.Find(declared, value => string.Equals(value, requested, StringComparison.OrdinalIgnoreCase));
        }

        if (framework is null)
        {
            return Result.Failed(new ReferenceFailure("locate", "テスト project の target framework を一つに決められない"));
        }

        if (!string.Equals(values.GetValueOrDefault("TargetFramework"), framework, StringComparison.Ordinal))
        {
            test = await PropertiesAsync(
                    projects.TestProjectPath,
                    [configuration, $"-p:TargetFramework={framework}"],
                    TestProperties,
                    directory,
                    timeout,
                    cancellation
                )
                .ConfigureAwait(false);
            if (test.IsFailed(out testFailure, out values))
            {
                return testFailure;
            }
        }

        return Launch(projects.TargetFramework is null ? projects : projects with { TargetFramework = framework }, values);
    }

    /// <summary>評価した property からのテストの起動の特定</summary>
    private static Result<NativeTestLaunch, ReferenceFailure> Launch(
        TargetProjects projects,
        IReadOnlyDictionary<string, string> values
    )
    {
        var targetPath = values.GetValueOrDefault("TargetPath") ?? "";
        if (Runner(values) is not { } runner)
        {
            return Result.Failed(new ReferenceFailure("locate", $"{projects.TestProjectPath} は MSBuild の評価でテスト project ではない"));
        }

        return targetPath.Length > 0 && File.Exists(targetPath)
            ? Result.Succeeded(new NativeTestLaunch(runner, projects.TestProjectPath, targetPath, projects.Configuration) { TargetFramework = projects.TargetFramework })
            : Result.Failed(new ReferenceFailure("locate", $"テスト assembly '{targetPath}' が build の後に無い"));
    }

    /// <summary>評価した property からのテストの起動の形。テスト project でなければ不在</summary>
    private static NativeRunner? Runner(IReadOnlyDictionary<string, string> values)
    {
        if (IsTrue(values, "IsTestingPlatformApplication"))
        {
            return NativeRunner.TestingPlatformApplication;
        }

        return IsTrue(values, "IsTestProject") ? NativeRunner.Vstest : null;
    }

    /// <summary>宣言された target framework の列</summary>
    private static string[] Frameworks(IReadOnlyDictionary<string, string> values)
    {
        if (values.GetValueOrDefault("TargetFrameworks") is { Length: > 0 } plural)
        {
            return plural.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return values.GetValueOrDefault("TargetFramework") is { Length: > 0 } single ? [single] : [];
    }

    /// <summary>property が真か</summary>
    private static bool IsTrue(IReadOnlyDictionary<string, string> values, string name) =>
        string.Equals(values.GetValueOrDefault(name), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>`dotnet msbuild -getProperty` による評価の値</summary>
    private static async Task<Result<IReadOnlyDictionary<string, string>, ReferenceFailure>> PropertiesAsync(
        string project,
        IReadOnlyList<string> globalProperties,
        IReadOnlyList<string> names,
        string directory,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        IReadOnlyList<string> arguments =
        [
            "msbuild",
            project,
            .. globalProperties,
            "-nodeReuse:false",
            .. names.Select(name => $"-getProperty:{name}"),
        ];
        var exit = await ChildProcesses.RunDotnetAsync(arguments, directory, timeout, cancellation).ConfigureAwait(false);
        if (Failure(exit, "evaluate") is { } failed)
        {
            return Result.Failed(failed);
        }

        return ParseProperties(exit.OutputTail) is { } values
            ? Result.Succeeded(values)
            : Result.Failed(new ReferenceFailure("evaluate", $"{project} の property を読めない: {exit.OutputTail}"));
    }

    /// <summary>`-getProperty` の JSON 出力の読み取り。読めなければ不在</summary>
    /// <param name="output">dotnet msbuild の標準出力</param>
    /// <returns>property の名前から値への対応か不在</returns>
    public static IReadOnlyDictionary<string, string>? ParseProperties(string output)
    {
        var start = output.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(output[start..]);
            return document.RootElement.TryGetProperty("Properties", out var properties)
                ? properties.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>子 process の終わり方の失敗への写像。正常に終われば不在</summary>
    private static ReferenceFailure? Failure(ChildExit exit, string stage) =>
        exit switch
        {
            { Cancelled: true } => new ReferenceFailure("cancelled", "取り消しを受けて止めた"),
            { TimedOut: true } => new ReferenceFailure($"{stage}-timeout", $"期限を超えて止めた: {exit.OutputTail}"),
            { StartFailure: { } reason } => new ReferenceFailure($"{stage}-start", reason),
            { ExitCode: 0 } => null,
            _ => new ReferenceFailure(stage, $"終了コード {exit.ExitCode}: {exit.OutputTail}"),
        };
}
