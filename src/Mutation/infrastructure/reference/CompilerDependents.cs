using Mutation.Infrastructure.Msbuild;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

/// <summary>対象の参照用の形が変わったときに作り直す、対象のほかの csc の特定</summary>
/// <remarks>
/// 同じ build の全ての csc を渡し、どれがテストの実行に届き、どれが対象の出力を参照するかは、検査器が file の内容で決める。
/// 対象へ ProjectReference で届くのに csc の記録が無い project (F# や VB) は、作り直せない
/// </remarks>
internal static class CompilerDependents
{
    /// <summary>対象のほかの csc の記録と、作り直しを全ては追えない理由</summary>
    /// <param name="build">対象を compile した build の記録</param>
    /// <param name="site">対象の csc の場所</param>
    /// <param name="testProject">テスト project の絶対 path</param>
    /// <param name="rewrites">csc の後で中間の assembly を書き換えうる task</param>
    /// <returns>csc を起動した順の記録と、追えない理由。追えれば理由は不在</returns>
    internal static (IReadOnlyList<ProbeDependent> Dependents, string? Obstacle) Read(
        RecordedBuild build, CompilerSite site, string testProject, AssemblyRewrites rewrites)
    {
        var subject = site.Invocation.ProjectFile;
        ProbeDependent[] dependents =
        [
            .. build.Compilations.Where(compilation => !CompilerSites.Same(compilation.Invocation, site.Invocation)).Select(compilation => new ProbeDependent(
                compilation.Invocation.ProjectFile, compilation.Invocation.Arguments,
                CompilerSites.Dll(compilation.Compiler) != site.Compiler ? "対象と異なる csc で compile した" : rewrites.Suspect(compilation.Invocation))),
        ];
        var recorded = build.Compilations.Select(compilation => compilation.Invocation.ProjectFile).ToHashSet(RecordedBuild.Paths);
        var missing = Closure(build.References, testProject)
            .Where(project => !recorded.Contains(project) && Closure(build.References, project).Contains(subject))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
        return (dependents, missing is null ? null : $"{Path.GetFileName(missing)}: 対象を参照するが、csc の記録が無い");
    }

    /// <summary>project と、そこから ProjectReference で届く全ての project</summary>
    private static HashSet<string> Closure(IReadOnlyDictionary<string, IReadOnlySet<string>> references, string project)
    {
        var closure = new HashSet<string>(RecordedBuild.Paths) { project };
        var pending = new Queue<string>(closure);
        while (pending.TryDequeue(out var current))
        {
            foreach (var next in references.TryGetValue(current, out var direct) ? direct.Where(closure.Add) : [])
            {
                pending.Enqueue(next);
            }
        }

        return closure;
    }
}
