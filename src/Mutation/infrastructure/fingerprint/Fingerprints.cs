using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure;

/// <summary>指紋計算による IFingerprints の adapter</summary>
public sealed class Fingerprints : IFingerprints
{
    /// <inheritdoc />
    public RunClosure? Capture(ReuseSettings settings, string outputDirectory, WorkerHost worker) =>
        CompilationFingerprint.Capture(settings, outputDirectory, worker);

    /// <inheritdoc />
    public TargetInputs Observe(
        RunClosure? run,
        CscInvocation invocation,
        TargetGraph graph,
        string testAssemblyPath,
        ChangedLines? changes,
        string selection
    )
    {
        var watch = InputWatch.Capture(graph, testAssemblyPath);
        return new TargetInputs(
            run is null
                ? null
                : CompilationFingerprint.Compute(
                    run,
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
