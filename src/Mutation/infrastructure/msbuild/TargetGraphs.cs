using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.Infrastructure.Msbuild;

/// <summary>MSBuild の project 参照と compiler 入力からの対象依存関係の導出</summary>
/// <remarks>
/// 参照関係の読み取り元は MSBuild の評価の ProjectReference
/// assembly 名や出力 directory の推測による代用なし
/// </remarks>
internal static class TargetGraphs
{
    /// <summary>対象とテストとそれらが参照する project の入力の組み立て</summary>
    /// <param name="sut">対象 project の csc 呼び出し</param>
    /// <param name="test">テスト project の csc 呼び出し</param>
    /// <param name="compiled">build に含まれた全 project の csc 呼び出し</param>
    /// <param name="references">project の絶対 path ごとに示す直接参照先の project の絶対 path</param>
    /// <returns>
    /// 対象とテストと参照する project の入力
    /// C# でない project のように csc の記録を持たない参照先は入力の不明な project として保持
    /// </returns>
    public static TargetGraph Build(
        CscInvocation sut,
        CscInvocation test,
        IReadOnlyList<CscInvocation> compiled,
        IReadOnlyDictionary<string, IReadOnlySet<string>> references
    )
    {
        var referenced = ReferencedProjects(references, sut.ProjectFile, test.ProjectFile);
        ProjectInputs[] upstream =
        [
            .. compiled
                .Where(invocation => referenced.Contains(invocation.ProjectFile))
                .Select(Inputs),
        ];
        referenced.ExceptWith(compiled.Select(invocation => invocation.ProjectFile));
        return new TargetGraph(Inputs(sut), Inputs(test), upstream, [.. referenced]);
    }

    /// <summary>project の変更判定用入力の抽出</summary>
    /// <param name="invocation">binlog に記録された compiler 呼出し</param>
    /// <returns>ソースとそれ以外の生成入力</returns>
    private static ProjectInputs Inputs(CscInvocation invocation)
    {
        var baseDirectory = Path.GetDirectoryName(invocation.ProjectFile)!;
        var arguments = CSharpCommandLineParser.Default.Parse(
            invocation.Arguments,
            baseDirectory,
            sdkDirectory: null
        );
        return new ProjectInputs(
            invocation.ProjectFile,
            [.. CompilerInputs.Sources(arguments, baseDirectory)],
            [
                .. CompilerInputs.References(arguments, baseDirectory),
                .. CompilerInputs.Auxiliary(arguments, baseDirectory),
            ]
        )
        {
            Arguments = invocation.Arguments,
        };
    }

    /// <summary>対象とテストから辿れる推移的な project 参照の列挙</summary>
    /// <param name="references">project ごとの直接の参照</param>
    /// <param name="sut">対象 project の絶対 path</param>
    /// <param name="test">テスト project の絶対 path</param>
    /// <returns>対象とテスト自身を除く参照先 project の絶対 path</returns>
    private static HashSet<string> ReferencedProjects(
        IReadOnlyDictionary<string, IReadOnlySet<string>> references,
        string sut,
        string test
    )
    {
        var visited = new HashSet<string>(RecordedBuild.Paths);
        var pending = new Stack<string>([sut, test]);
        while (pending.TryPop(out var path))
        {
            if (visited.Add(path) && references.TryGetValue(path, out var direct))
            {
                foreach (var reference in direct)
                {
                    pending.Push(reference);
                }
            }
        }

        visited.Remove(sut);
        visited.Remove(test);
        return visited;
    }
}
