using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>採番済みの変異を織り込んだ構文木とそれを束ねた compilation の組み立て</summary>
internal static class SchemataWeaving
{
    /// <summary>
    /// 変異の切り替えを読む生成ソースの構文木
    /// rollback の回をまたいでの共有
    /// </summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="count">採番済みの変異の数</param>
    /// <param name="address">この変異 assembly だけの宛先</param>
    /// <returns>対象の parse 設定で読んだ構文木</returns>
    internal static SyntaxTree SwitchTree(LoadedTarget target, int count, string address) =>
        CSharpSyntaxTree.ParseText(
            MutantSwitchSource.Render(count, address, target.AggregateCoverageOnly),
            target.ParseOptions,
            path: "MutantSwitch.g.cs"
        );

    /// <summary>計装済みの構文木と切り替えの構文木を元の参照と設定で束ねた compilation</summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="mutatedTrees">元のコンパイル順の計装済み構文木</param>
    /// <param name="switchTree">変異の切り替えを読む生成ソースの構文木</param>
    /// <returns>emit する compilation</returns>
    internal static CSharpCompilation Compilation(
        LoadedTarget target,
        IEnumerable<SyntaxTree> mutatedTrees,
        SyntaxTree switchTree
    ) =>
        CSharpCompilation.Create(
            target.Arguments.CompilationName,
            mutatedTrees.Append(switchTree),
            target.OriginalCompilation.References,
            target.OriginalCompilation.Options
        );

    /// <summary>
    /// 元のコンパイル順を保った計装済み構文木の列
    /// 全ての文書で static 初期化を包む処理
    /// 理由は変異させない文書や生成コードの初期化も変異へ届くこと
    /// </summary>
    /// <param name="target">生成ソースを含む元のコンパイル</param>
    /// <param name="collected">手書きソースごとの計装対象</param>
    /// <param name="disabled">rollback で除外する変異番号</param>
    /// <returns>不変の構文木を共有するコンパイル入力</returns>
    internal static SyntaxTree[] RewriteAll(
        LoadedTarget target,
        CollectedMutations collected,
        IReadOnlySet<int> disabled
    ) =>
        target
            .OriginalCompilation.SyntaxTrees.AsParallel()
            .AsOrdered()
            .Select(tree =>
            {
                var root = tree.GetRoot();
                var rewritten = collected.NumberedByTree.TryGetValue(tree, out var candidates)
                    ? SchemataRewriter.Rewrite(root, candidates, disabled)
                    : root;
                if (!target.AggregateCoverageOnly)
                    rewritten = StaticContextRewriter.Rewrite(
                        rewritten,
                        target.OriginalCompilation.GetSemanticModel(tree)
                    );
                return ReferenceEquals(root, rewritten)
                    ? tree
                    : tree.WithRootAndOptions(rewritten, tree.Options);
            })
            .ToArray();
}
