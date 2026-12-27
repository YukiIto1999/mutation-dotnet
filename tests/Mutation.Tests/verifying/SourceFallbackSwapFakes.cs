using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>候補群の作業領域を開かせず、開こうとした回数を記録する代役</summary>
    private sealed class Workspaces : IReferenceWorkspaces
    {
        public const string Stage = "input";
        public const string Detail = "代役は作業領域を作らない";

        /// <summary>作業領域を求められた回数</summary>
        public int Prepared { get; private set; }

        public Result<ReferenceLayout, ReferenceFailure> Prepare(
            IReadOnlyList<string> roots,
            string? scratch,
            IReadOnlyList<string> projects,
            IgnoredOmissions omissions,
            string output
        )
        {
            Prepared++;
            return Result.Failed(new ReferenceFailure(Stage, Detail));
        }

        public Result<ReferenceLayout, ReferenceFailure> Materialize(ReferenceLayout layout) =>
            throw new NotSupportedException();

        public ReferenceFailure? CheckIgnoredInputs(ReferenceLayout layout, string binlog) =>
            throw new NotSupportedException();

        public Result<ReferenceLayout, ReferenceFailure> Apply(
            ReferenceLayout layout,
            ReferenceMutant mutant
        ) => throw new NotSupportedException();

        public ReferenceFailure? Restore(ReferenceLayout layout, string document) =>
            throw new NotSupportedException();

        public WorkspaceMark Mark(ReferenceLayout layout) => throw new NotSupportedException();

        public ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark) =>
            throw new NotSupportedException();

        public void Remove(ReferenceLayout layout) => throw new NotSupportedException();
    }

    /// <summary>差し替えの記録を書いた path だけを返す代役</summary>
    private sealed class Reports : IReferenceReports
    {
        public string WriteCandidates(string outputDirectory, ReferenceCatalog catalog) =>
            throw new NotSupportedException();

        public string WriteResult(string outputDirectory, ReferenceResult result) =>
            throw new NotSupportedException();

        public string WriteProbe(string outputDirectory, Mutant mutant, string detail) =>
            Path.Combine(outputDirectory, "probe.json");

        public string WriteSwap(
            string outputDirectory,
            Mutant mutant,
            IReadOnlyList<CompiledAssembly> assemblies,
            NativeTestRun run,
            ReferenceVerdict verdict
        ) => Path.Combine(outputDirectory, "result.json");
    }

    /// <summary>この経路が呼ばない port の代役</summary>
    private sealed class Unused : IReferenceMutants, INativeTestRuns
    {
        public IReadOnlyList<ReferenceMutant> Enumerate(
            CscInvocation sut,
            IReadOnlySet<string> documents,
            IReadOnlyList<string>? operators = null
        ) => throw new NotSupportedException();

        public Task<NativeTestRun> RunAsync(
            NativeTestLaunch launch,
            IReadOnlyList<string> uids,
            string resultsDirectory,
            string? publishedDirectory,
            RunLimits limits,
            CancellationToken cancellation
        ) => throw new NotSupportedException();

        public Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(
            NativeTestLaunch launch,
            IReadOnlyList<string> uids
        ) => throw new NotSupportedException();

        public Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(
            NativeTestLaunch launch,
            IReadOnlyList<string> uids
        ) => throw new NotSupportedException();
    }
}
