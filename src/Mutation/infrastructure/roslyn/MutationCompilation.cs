using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>Roslyn 再構築と schemata コンパイルによる IMutationCompilation の adapter</summary>
public sealed class MutationCompilation : IMutationCompilation
{
    /// <inheritdoc />
    public Task<Result<MutatedArtifact, PipelineFailure>> CompileAsync(
        CscInvocation sut,
        string mutatedDirectory,
        MutationPolicy policy,
        bool aggregateCoverageOnly,
        CancellationToken cancellation
    ) =>
        SchemataCompiler.CompileAsync(
            TargetCompilationLoader.Load(sut, aggregateCoverageOnly),
            mutatedDirectory,
            policy,
            cancellation
        );
}
