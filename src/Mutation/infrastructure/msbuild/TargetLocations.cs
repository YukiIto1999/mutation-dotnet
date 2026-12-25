using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>binlog 読取による ILocateTargets の adapter</summary>
public sealed class TargetLocations : ILocateTargets
{
    /// <inheritdoc />
    public Result<IReadOnlyList<Result<LocatedTarget, PipelineFailure>>, PipelineFailure> Locate(
        string binlogPath,
        IReadOnlyList<TargetProjects> projects
    ) =>
        BinlogCompilations.Read(binlogPath).IsFailed(out var failure, out var build)
            ? failure
            : Result.Succeeded<IReadOnlyList<Result<LocatedTarget, PipelineFailure>>>([.. projects.Select(project => Locate(build, project))]);

    /// <summary>読み取った build の記録からの、対象一件の特定</summary>
    /// <remarks>テスト assembly は、選んだテストの compile の評価が示す TargetPath。obj から bin への置換で推測しない</remarks>
    /// <param name="build">成功した build の記録</param>
    /// <param name="projects">対象とテストの project の特定</param>
    /// <returns>成功なら対象の csc 呼び出しとテスト assembly と project の入力</returns>
    internal static Result<LocatedTarget, PipelineFailure> Locate(RecordedBuild build, TargetProjects projects)
    {
        var selected = TargetSelection.Select(build.Compilations, build.Frameworks, projects);
        if (selected.IsFailed(out var failure, out var pair))
        {
            return failure;
        }

        if (!File.Exists(pair.TestAssembly))
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.NoTestsFound(pair.TestAssembly));
        }

        var compiled = pair.Sut.Invocation.OutputPath;
        var deployed = Path.Combine(Path.GetDirectoryName(pair.TestAssembly)!, Path.GetFileNameWithoutExtension(compiled) + ".dll");
        if (!SameImage(compiled, deployed))
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.CompilationUnresolved(projects.ProjectPath,
                $"コンパイラの実装 DLL '{compiled}' とテストに配備した '{deployed}' の内容を一致と確認できない。配備後のソース変異は reference で検査する"));
        }

        var graph = TargetGraphs.Build(
            pair.Sut.Invocation,
            pair.Test.Invocation,
            [.. build.Compilations.Select(compilation => compilation.Invocation)],
            build.References
        );
        return Result.Succeeded(new LocatedTarget(pair.Sut.Invocation, pair.TestAssembly, graph) { TestRunner = pair.Test.TestRunner });
    }

    /// <summary>元の対照で読み込む DLL と変異を生成するコンパイラ出力との内容照合</summary>
    /// <param name="compiled">参照専用でないコンパイラ出力のパス</param>
    /// <param name="deployed">元の対照に使う DLL のパス</param>
    /// <returns>両ファイルを最後まで読み同一の内容を確認できた場合は真</returns>
    private static bool SameImage(string compiled, string deployed)
    {
        try
        {
            using var source = File.OpenRead(compiled);
            using var target = File.OpenRead(deployed);
            if (source.Length != target.Length)
            {
                return false;
            }
            Span<byte> left = stackalloc byte[4096];
            Span<byte> right = stackalloc byte[4096];
            while (true)
            {
                var count = source.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
                if (target.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != count
                    || !left[..count].SequenceEqual(right[..count]))
                {
                    return false;
                }
                if (count < left.Length)
                {
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
