using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>設定した失敗と結果を使って適用中の変異ごとの build と検査器と候補の列挙を演じる port</summary>
internal sealed partial class ReferenceScene
{
    /// <inheritdoc/>
    public Task<ReferenceFailure?> RebuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string control,
        TimeSpan timeout,
        CancellationToken cancellation
    ) => Task.FromResult(Build(evidenceDirectory));

    /// <inheritdoc/>
    public Task<Result<ReferenceBuild, ReferenceFailure>> BuildAsync(
        TargetProjects projects,
        string evidenceDirectory,
        string? control,
        TimeSpan timeout,
        CancellationToken cancellation
    ) =>
        Task.FromResult<Result<ReferenceBuild, ReferenceFailure>>(
            Build(evidenceDirectory) is { } failure
                ? Result.Failed(failure)
                : Result.Succeeded(
                    new ReferenceBuild(
                        new CscInvocation(projects.ProjectPath, [], "obj/Target.dll"),
                        Launches.GetValueOrDefault(built, Launch),
                        Path.Combine(evidenceDirectory, "build.binlog")
                    )
                )
        );

    /// <inheritdoc/>
    public Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
        ProbeSubject subject,
        IReadOnlyList<Mutant> mutants,
        string emitDirectory,
        Action<Mutant, ProbeOutcome> probed,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        Probed.AddRange(mutants.Select(mutant => mutant.ReferenceKey));
        return Task.FromResult<IReadOnlyList<ProbeOutcome>>([
            .. mutants.Select(mutant =>
                Probes.GetValueOrDefault(mutant.ReferenceKey ?? "")
                ?? new ProbeOutcome.Unavailable("検査器を使えない")
            ),
        ]);
    }

    /// <inheritdoc/>
    public IReadOnlyList<ReferenceMutant> Enumerate(
        CscInvocation sut,
        IReadOnlySet<string> documents,
        IReadOnlyList<string>? operators = null
    )
    {
        Enumerated.Add((documents, operators));
        return
        [
            .. Candidates.Where(c =>
                documents.Contains(c.DocumentPath)
                && (
                    operators is null
                    || operators.Contains(c.OperatorName, StringComparer.OrdinalIgnoreCase)
                )
            ),
        ];
    }

    /// <summary>適用中の変異の build の記録とその失敗</summary>
    private ReferenceFailure? Build(string evidenceDirectory)
    {
        built = applied ?? Original;
        Builds.Add((built, evidenceDirectory));
        var failure = BuildFailures.GetValueOrDefault(built);
        OnBuilt(built);
        return failure;
    }
}
