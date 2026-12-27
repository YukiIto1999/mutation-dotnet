using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>全変異を織り込んだ assembly の一括コンパイル</summary>
public static class SchemataCompiler
{
    /// <summary>候補収集から emit までの遂行。失敗した変異は rollback で確定させる形</summary>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="outputDirectory">変異 assembly を書き出す directory</param>
    /// <param name="policy">どこを変異させるかの選別方針</param>
    /// <param name="cancellation">変異生成を中断する要求</param>
    /// <returns>成功なら成果一式、失敗なら診断付きの失敗</returns>
    public static async Task<Result<MutatedArtifact, PipelineFailure>> CompileAsync(
        LoadedTarget target,
        string outputDirectory,
        MutationPolicy policy,
        CancellationToken cancellation = default
    )
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var collected = await MutationNumbering
                .CollectAsync(target, policy, cancellation)
                .ConfigureAwait(false);
            return Compile(target, outputDirectory, collected, stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.Interrupted());
        }
    }

    /// <summary>採番済みの候補の織り込みと emit。error を帰した変異を無効化し、emit が成功するか帰せる変異が尽きるまで繰り返す形</summary>
    /// <remarks>前の error に隠れた error は次の回に現れるので、回数の上限を置かない。無効化した変異は毎回増えるので必ず終わる</remarks>
    /// <param name="target">変異対象のコンパイル入力一式</param>
    /// <param name="outputDirectory">変異 assembly を書き出す directory</param>
    /// <param name="collected">採番済みの候補</param>
    /// <param name="mutateMs">候補の収集にかかった時間</param>
    /// <returns>成功なら成果一式、失敗なら診断付きの失敗</returns>
    internal static Result<MutatedArtifact, PipelineFailure> Compile(
        LoadedTarget target,
        string outputDirectory,
        CollectedMutations collected,
        double mutateMs
    )
    {
        if (collected.Mutants.Count == 0 && collected.SourceOnly.Count != 0)
        {
            return Result.Succeeded(
                new MutatedArtifact([], new HashSet<MutantId>(), null, mutateMs, 0)
                {
                    SourceOnly = collected.SourceOnly,
                }
            );
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var address = Guid.NewGuid().ToString("N");
        var switchTree = CSharpSyntaxTree.ParseText(
            MutantSwitchSource.Render(
                collected.Mutants.Count,
                address,
                target.AggregateCoverageOnly
            ),
            target.ParseOptions,
            path: "MutantSwitch.g.cs"
        );
        var disabled = new HashSet<int>();
        while (true)
        {
            var mutatedTrees = RewriteAll(target, collected, disabled);
            var compilation = CSharpCompilation.Create(
                target.Arguments.CompilationName,
                mutatedTrees.Append(switchTree),
                target.OriginalCompilation.References,
                target.OriginalCompilation.Options
            );
            Result<string, IReadOnlyList<Diagnostic>> emitted;
            try
            {
                emitted = SchemataEmission.Emit(compilation, target, outputDirectory);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Fallback(
                    $"emit が例外で失敗した: {exception.Message}",
                    mutatedTrees,
                    outputDirectory,
                    collected,
                    mutateMs,
                    stopwatch.Elapsed.TotalMilliseconds
                );
            }

            if (!emitted.IsFailed(out var emitFailure, out var outputPath))
            {
                return Result.Succeeded(
                    new MutatedArtifact(
                        collected.Mutants,
                        disabled.Select(id => new MutantId(id)).ToHashSet(),
                        new MutatedAssembly(outputPath, address),
                        mutateMs,
                        stopwatch.Elapsed.TotalMilliseconds
                    )
                    {
                        SourceOnly = collected.SourceOnly,
                    }
                );
            }

            var errors = emitFailure.Failure;
            var culprits = RollbackAnalysis.FindCulprits(errors);
            if (culprits.All(disabled.Contains))
            {
                return Fallback(
                    SchemataEmission.Render(errors),
                    mutatedTrees,
                    outputDirectory,
                    collected,
                    mutateMs,
                    stopwatch.Elapsed.TotalMilliseconds
                );
            }

            disabled.UnionWith(culprits);
        }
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
        var dumped = SchemataEmission.DumpSources(
            mutatedTrees,
            Path.Combine(outputDirectory, "failed-sources")
        );
        var reason = $"{message}\n書換後のソース: {dumped}";
        if (collected.Mutants.Count == 0 && collected.SourceOnly.Count == 0)
        {
            return Result.Failed<PipelineFailure>(new PipelineFailure.CompileFailed(reason));
        }

        return Result.Succeeded(
            new MutatedArtifact([], new HashSet<MutantId>(), null, mutateMs, compileMs)
            {
                SourceOnly = [.. collected.Mutants, .. collected.SourceOnly],
                SchemataFailure = reason,
            }
        );
    }

    /// <summary>元のコンパイル順を保った計装済み構文木の列。static 初期化は、変異させない文書や生成コードのものも変異へ届くので、全ての文書で包む</summary>
    /// <param name="target">生成ソースを含む元のコンパイル</param>
    /// <param name="collected">手書きソースごとの計装対象</param>
    /// <param name="disabled">rollback で除外する変異番号</param>
    /// <returns>不変の構文木を共有するコンパイル入力</returns>
    private static SyntaxTree[] RewriteAll(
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
