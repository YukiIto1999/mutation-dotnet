using Mutation.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using TypeModeling.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>全変異を織り込んだ assembly の一括コンパイル</summary>
public static class SchemataCompiler
{
    /// <summary>rollback を試す回数の上限</summary>
    private const int MaxRollbackRounds = 5;

    /// <summary>候補収集から emit までの遂行。失敗した変異は rollback で確定させる形</summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="outputDirectory">変異 assembly を書き出す directory</param>
    /// <param name="policy">どこを変異させるかの選別方針</param>
    /// <returns>成功なら成果一式、失敗なら診断付きの失敗</returns>
    public static Result<MutatedArtifact, PipelineFailure> Compile(
        LoadedTarget target,
        string outputDirectory,
        MutationPolicy policy
    )
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var collected = MutationNumbering.Collect(target, policy);
        var mutateMs = stopwatch.Elapsed.TotalMilliseconds;
        stopwatch.Restart();
        var switchTree = CSharpSyntaxTree.ParseText(
            MutantSwitchSource.Render(collected.Mutants.Count),
            target.ParseOptions,
            path: "MutantSwitch.g.cs"
        );
        var disabled = new HashSet<int>();
        var disabledStatics = new HashSet<string>();
        Dictionary<SyntaxTree, SyntaxTree> mutatedTrees = [];
        for (var round = 0; round < MaxRollbackRounds; round++)
        {
            mutatedTrees = RewriteAll(target, collected, disabled, disabledStatics);
            var compilation = BuildCompilation(target, mutatedTrees.Values, switchTree);
            Result<string, IReadOnlyList<Diagnostic>> emitted;
            try
            {
                emitted = SchemataEmission.Emit(compilation, target, outputDirectory);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Fallback($"emit が例外で失敗した: {exception.Message}", mutatedTrees.Values, outputDirectory, collected, mutateMs, stopwatch.Elapsed.TotalMilliseconds);
            }

            if (!emitted.IsFailed(out var emitFailure, out var outputPath))
            {
                return Result.Succeeded(
                    new MutatedArtifact(
                        collected.Mutants,
                        disabled.Select(id => new MutantId(id)).ToHashSet(),
                        outputPath,
                        mutateMs,
                        stopwatch.Elapsed.TotalMilliseconds
                    ) { SourceOnly = collected.SourceOnly }
                );
            }

            var errors = emitFailure.Failure;
            var culprits = RollbackAnalysis.FindCulprits(errors);
            if (culprits.IsEmpty)
            {
                return Fallback(SchemataEmission.Render(errors), mutatedTrees.Values, outputDirectory, collected, mutateMs, stopwatch.Elapsed.TotalMilliseconds);
            }

            disabled.UnionWith(culprits.MutantIds);
            disabledStatics.UnionWith(culprits.StaticKeys);
        }

        return Fallback($"rollback を {MaxRollbackRounds} 回試しても emit が成功しない", mutatedTrees.Values, outputDirectory, collected, mutateMs, stopwatch.Elapsed.TotalMilliseconds);
    }

    /// <summary>書換後ソースを診断用に残した上でのコンパイル失敗</summary>
    private static Result<MutatedArtifact, PipelineFailure> Fallback(
        string message,
        IEnumerable<SyntaxTree> mutatedTrees,
        string outputDirectory,
        CollectedMutations collected,
        double mutateMs,
        double compileMs
    )
    {
        var dumped = SchemataEmission.DumpSources(mutatedTrees, Path.Combine(outputDirectory, "failed-sources"));
        var reason = $"{message}\n書換後のソース: {dumped}";
        if (collected.Mutants.Count == 0 && collected.SourceOnly.Count == 0)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.CompileFailed(reason));
        }

        return Result.Succeeded(new MutatedArtifact([], new HashSet<MutantId>(), "", mutateMs, compileMs)
        {
            SourceOnly = [.. collected.Mutants, .. collected.SourceOnly],
            SchemataFailure = reason,
        });
    }

    /// <summary>全構文木への schemata と static 追跡の織り込み</summary>
    private static Dictionary<SyntaxTree, SyntaxTree> RewriteAll(
        LoadedTarget target,
        CollectedMutations collected,
        IReadOnlySet<int> disabled,
        IReadOnlySet<string> disabledStatics
    ) =>
        target
            .SourceTrees.AsParallel()
            .Select(tree =>
            {
                var schemata = SchemataRewriter.Rewrite(tree.GetRoot(), collected.NumberedByTree[tree], disabled);
                var tracked = StaticContextRewriter.Rewrite(schemata, collected.StaticTypesByTree[tree], disabledStatics);
                return (Original: tree, Mutated: tree.WithRootAndOptions(tracked, target.ParseOptions));
            })
            .ToDictionary(pair => pair.Original, pair => pair.Mutated);

    /// <summary>書換後ソースと生成コードと切替クラスからのコンパイルの組み立て</summary>
    private static CSharpCompilation BuildCompilation(
        LoadedTarget target,
        IEnumerable<SyntaxTree> mutatedTrees,
        SyntaxTree switchTree
    )
    {
        var sourceTrees = target.SourceTrees.ToHashSet();
        var generatedTrees = target.OriginalCompilation.SyntaxTrees.Where(t => !sourceTrees.Contains(t));
        return CSharpCompilation.Create(
            target.Arguments.CompilationName,
            mutatedTrees.Concat(generatedTrees).Append(switchTree),
            target.OriginalCompilation.References,
            target.OriginalCompilation.Options
        );
    }
}
