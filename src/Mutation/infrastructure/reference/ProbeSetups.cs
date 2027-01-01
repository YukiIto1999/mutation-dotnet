using Mutation.Infrastructure.Msbuild;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

/// <summary>検査器に開かせる build を build の記録から組み立てる処理</summary>
/// <remarks>
/// 渡すのは同じ build の全ての csc
/// どれがテストの実行に届きどれがほかの csc の出力を読むかは検査器が file の内容で決める事項
/// 添えるのは file の内容から言えない事情だけ
/// 添える事情は csc の後で出力を書き換えうる task とテストの project が必要とする project と csc の記録が無い project
/// </remarks>
internal static class ProbeSetups
{
    /// <summary>検査器に開かせる build</summary>
    /// <param name="build">対象を compile した build の記録</param>
    /// <param name="site">対象の csc の場所</param>
    /// <param name="testProject">テスト project の絶対 path</param>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="rewrites">csc の後で中間の assembly を書き換えうる task</param>
    /// <returns>csc を起動した順の記録を持つ build(対象の csc が記録に無ければ不在)</returns>
    internal static ProbeSetup? Read(
        RecordedBuild build,
        CompilerSite site,
        string testProject,
        string testOutput,
        AssemblyRewrites rewrites
    )
    {
        var required = Closure(build.References, testProject);
        var recorded = build
            .Compilations.Select(compilation => compilation.Invocation.ProjectFile)
            .ToHashSet(RecordedBuild.Paths);
        var target = build
            .Compilations.TakeWhile(compilation =>
                !CompilerSites.Same(compilation.Invocation, site.Invocation)
            )
            .Count();
        return target == build.Compilations.Count
            ? null
            : new ProbeSetup(
                [
                    .. build.Compilations.Select(compilation => new ProbeCompilation(
                        compilation.Invocation.ProjectFile,
                        compilation.Invocation.Arguments,
                        CompilerSites.Dll(compilation.Compiler) != site.Compiler
                            ? "対象と異なる csc で compile した"
                            : rewrites.Suspect(compilation.Invocation),
                        required.Contains(compilation.Invocation.ProjectFile)
                    )),
                ],
                target,
                testOutput,
                [
                    .. required
                        .Where(project => !recorded.Contains(project))
                        .Order(StringComparer.Ordinal)
                        .Select(project => new ProbeUnrecorded(
                            project,
                            [
                                .. Closure(build.References, project)
                                    .Where(reference => reference != project),
                            ]
                        )),
                ]
            );
    }

    /// <summary>project とそこから ProjectReference で届く全ての project</summary>
    private static HashSet<string> Closure(
        IReadOnlyDictionary<string, IReadOnlySet<string>> references,
        string project
    )
    {
        var closure = new HashSet<string>(RecordedBuild.Paths) { project };
        var pending = new Queue<string>(closure);
        while (pending.TryDequeue(out var current))
        {
            foreach (
                var next in references.TryGetValue(current, out var direct)
                    ? direct.Where(closure.Add)
                    : []
            )
            {
                pending.Enqueue(next);
            }
        }

        return closure;
    }
}
