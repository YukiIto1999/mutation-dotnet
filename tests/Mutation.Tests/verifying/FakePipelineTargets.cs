using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>対象ごとの準備と変異の生成を記録する port の代役</summary>
internal sealed partial class FakePipeline
{
    /// <summary>準備が受けた実行の制御と worker の host と置き場(呼び出しごとに一つ)</summary>
    public List<(
        ExecutionSettings Execution,
        WorkerHost Host,
        RunLayout Layout
    )> Prepared { get; } = [];

    /// <summary>変異を生成した対象の名前</summary>
    public List<string> Generated { get; } = [];

    /// <inheritdoc />
    public Task<
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure>
    > PrepareAsync(
        IReadOnlyList<TargetProjects> targets,
        RunLayout layout,
        ExecutionSettings execution,
        WorkerHost host,
        CancellationToken cancellation = default
    )
    {
        Prepared.Add((execution, host, layout));
        var prepared = targets
            .Zip(names)
            .Select(pair => PreparedOf(pair.First, pair.Second))
            .ToList();
        Result<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>, PipelineFailure> succeeded =
            Result.Succeeded<IReadOnlyList<Result<PreparedTarget, PipelineFailure>>>(prepared);
        return Task.FromResult(succeeded);
    }

    /// <summary>
    /// 準備に成功した対象一件
    /// 再利用の同一性は対象の名前から決まる値
    /// </summary>
    private Result<PreparedTarget, PipelineFailure> PreparedOf(
        TargetProjects request,
        string name
    ) =>
        Result.Succeeded<PreparedTarget>(
            new FakePreparedTarget(this, request, name)
            {
                TestRunner = Deployed,
                Subject = Subject,
                Inputs = Inputs,
            }
        );

    /// <summary>対象の名前から決まる再利用の同一性</summary>
    /// <param name="name">対象の名前</param>
    public static ReuseIdentity IdentityOf(string name) =>
        new($"closure:{name}", $"fingerprint:{name}", Result.Succeeded($"replay:{name}"));

    /// <summary>この検査環境の対象一件の変異生成</summary>
    /// <param name="Owner">検査環境</param>
    /// <param name="Request">対象の指定</param>
    /// <param name="TargetAssemblyName">対象の名前</param>
    private sealed record FakePreparedTarget(
        FakePipeline Owner,
        TargetProjects Request,
        string TargetAssemblyName
    )
        : PreparedTarget(
            Request,
            $"/work/{TargetAssemblyName}/{TargetAssemblyName}.Tests.dll",
            TargetAssemblyName,
            Result.Succeeded(Owner.Identity ?? IdentityOf(TargetAssemblyName)),
            null
        )
    {
        /// <inheritdoc />
        public override Task<Result<MutatedArtifact, PipelineFailure>> GenerateAsync(
            string mutatedDirectory,
            CancellationToken cancellation
        )
        {
            Owner.Generated.Add(TargetAssemblyName);
            Owner.OnGenerate();
            var assembly =
                Owner.Mutants.Count > 0
                    ? new MutatedAssembly(
                        Path.Combine(mutatedDirectory, TargetAssemblyName + ".dll"),
                        "address"
                    )
                    : null;
            return Task.FromResult<Result<MutatedArtifact, PipelineFailure>>(
                Result.Succeeded(
                    new MutatedArtifact(Owner.Mutants, Owner.CompileErrors, assembly, 0, 0)
                    {
                        SourceOnly = Owner.SourceOnly,
                        SchemataFailure = Owner.SchemataFailure,
                    }
                )
            );
        }
    }
}
