using System.Diagnostics;
using System.Text.Json;
using Mutation.Infrastructure.Dotnet;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>solution の C# project から、テスト project と、それが直接参照する solution 内の非テスト project の組を求める</summary>
/// <remarks>
/// テスト project は MSBuild の評価で `IsTestProject` か `IsTestingPlatformApplication` が true の project である。
/// test SDK の package が設定する property を読むため、先に solution を restore する。
/// target framework を複数持つ project は外側の評価で property が決まらないので、最初の target framework を指定して評価し直す
/// </remarks>
public static class SolutionTargets
{
    /// <summary>project の評価を同時に走らせる上限</summary>
    private static readonly int Parallelism = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>solution の対象 project とテスト project の組の解決</summary>
    /// <param name="solution">`.sln` か `.slnx` の path</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>対象 project とテスト project の絶対 path の組の列か、解決できない理由</returns>
    public static async Task<(IReadOnlyList<(string Project, string TestProject)> Pairs, string? Error)> ResolveAsync(string solution, CancellationToken cancellation)
    {
        var path = Path.GetFullPath(solution);
        var directory = Path.GetDirectoryName(path)!;
        var listed = await DotnetAsync(["sln", path, "list"], directory, cancellation).ConfigureAwait(false);
        if (listed.Code != 0)
        {
            return ([], $"dotnet sln list が失敗した: {listed.Output}");
        }

        var projects = listed.Output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(line => Path.GetFullPath(line, directory))
            .ToArray();
        var restored = await DotnetAsync(["restore", path, "--nologo", "-v:q"], directory, cancellation).ConfigureAwait(false);
        if (restored.Code != 0)
        {
            return ([], $"solution の restore が失敗した: {restored.Output}");
        }

        using var gate = new SemaphoreSlim(Parallelism);
        var evaluated = await Task.WhenAll(projects.Select(project => EvaluateAsync(project, gate, cancellation))).ConfigureAwait(false);
        if (evaluated.FirstOrDefault(project => project.Error is not null) is { Error: { } error })
        {
            return ([], error);
        }

        var pairs = Pairs(evaluated);
        return pairs.Length == 0 ? ([], $"{solution} にテスト project が参照する非テスト project が無い") : (pairs, null);
    }

    /// <summary>評価した project のうち、テストと、それが直接参照する非テストの組</summary>
    /// <param name="evaluated">solution の全ての project の評価の結果</param>
    /// <returns>対象 project とテスト project の絶対 path の組。solution の外の project は含まない</returns>
    internal static (string Project, string TestProject)[] Pairs(IReadOnlyList<Evaluation> evaluated)
    {
        var targets = evaluated.Where(project => !project.IsTest).Select(project => project.Path).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. evaluated
                .Where(project => project.IsTest)
                .SelectMany(test => test.References.Where(targets.Contains).Distinct(StringComparer.Ordinal).Select(reference => (reference, test.Path))),
        ];
    }

    /// <summary>project 一件の評価。テストかどうかと、直接参照する project の絶対 path</summary>
    private static async Task<Evaluation> EvaluateAsync(string project, SemaphoreSlim gate, CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var outer = await QueryAsync(project, null, cancellation).ConfigureAwait(false);
            return outer.Error is null && outer.Frameworks is [var first, _, ..] && !outer.IsTest
                ? await QueryAsync(project, first, cancellation).ConfigureAwait(false)
                : outer;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>MSBuild の property と item の問い合わせ</summary>
    private static async Task<Evaluation> QueryAsync(string project, string? framework, CancellationToken cancellation)
    {
        string[] arguments =
        [
            "msbuild", project, "-nologo", "-getProperty:IsTestProject", "-getProperty:IsTestingPlatformApplication",
            "-getProperty:TargetFrameworks", "-getItem:ProjectReference", .. framework is null ? Array.Empty<string>() : [$"-p:TargetFramework={framework}"],
        ];
        var queried = await DotnetAsync(arguments, Path.GetDirectoryName(project)!, cancellation).ConfigureAwait(false);
        if (queried.Code != 0)
        {
            return new Evaluation(project, false, [], [], $"{project} の評価が失敗した: {queried.Output}");
        }

        using var document = JsonDocument.Parse(queried.Output);
        var properties = document.RootElement.GetProperty("Properties");
        var isTest = IsTrue(properties, "IsTestProject") || IsTrue(properties, "IsTestingPlatformApplication");
        var frameworks = (properties.GetProperty("TargetFrameworks").GetString() ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var references = document.RootElement.GetProperty("Items").TryGetProperty("ProjectReference", out var items)
            ? items.EnumerateArray().Select(item => Path.GetFullPath(item.GetProperty("FullPath").GetString()!)).ToArray()
            : [];
        return new Evaluation(project, isTest, references, frameworks, null);
    }

    /// <summary>property が大文字小文字を問わず true か</summary>
    private static bool IsTrue(JsonElement properties, string name) =>
        string.Equals(properties.GetProperty(name).GetString(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>dotnet の子 process の終了コードと標準出力。失敗時は標準エラーを足す</summary>
    internal static async Task<(int Code, string Output)> DotnetAsync(IReadOnlyList<string> arguments, string directory, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(DotnetHost.Resolve())
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet を起動できない");
        var output = process.StandardOutput.ReadToEndAsync(cancellation);
        var error = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        var text = await output.ConfigureAwait(false);
        return (process.ExitCode, process.ExitCode == 0 ? text : text + await error.ConfigureAwait(false));
    }

    /// <summary>project 一件の評価の結果</summary>
    /// <param name="Path">project の絶対 path</param>
    /// <param name="IsTest">テスト project か</param>
    /// <param name="References">直接参照する project の絶対 path</param>
    /// <param name="Frameworks">TargetFrameworks に並べた target framework</param>
    /// <param name="Error">評価できなかった理由</param>
    internal sealed record Evaluation(string Path, bool IsTest, IReadOnlyList<string> References, IReadOnlyList<string> Frameworks, string? Error);
}
