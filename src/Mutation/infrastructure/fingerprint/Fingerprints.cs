using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure;

/// <summary>指紋計算による IFingerprints の adapter</summary>
public sealed class Fingerprints : IFingerprints
{
    /// <inheritdoc />
    public Result<RunClosure, UnverifiedInput> Capture(
        ReuseSettings settings,
        string outputDirectory,
        WorkerHost worker
    ) => CompilationFingerprint.Capture(settings, outputDirectory, worker);

    /// <inheritdoc />
    public TargetInputs Observe(
        Result<RunClosure, UnverifiedInput> run,
        CscInvocation invocation,
        TargetGraph graph,
        string testAssemblyPath,
        ChangedLines? changes,
        string selection
    )
    {
        var watch = InputWatch.Capture(graph, testAssemblyPath);
        return new TargetInputs(
            run.IsFailed(out var unverified, out var closure)
                ? unverified
                : CompilationFingerprint.Compute(
                    closure,
                    invocation,
                    graph,
                    testAssemblyPath,
                    changes,
                    selection,
                    watch.Hashes()
                ),
            watch
        );
    }
}
