using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>二件を要求した run の条件と応答の組み立て(判定に渡すのは run の応答)</summary>
internal static class RunEvidenceInputs
{
    /// <summary>二件を要求して最初の失敗で打ち切る run の条件</summary>
    internal static RunExpectation Expect() =>
        new(["a", "b"], AllFailures: false, NoCoverageIfUnreached: false);

    /// <summary>結末と識別子の列を持つ run の応答</summary>
    internal static WorkerResponse.RunCompleted Completed(
        string outcome,
        IReadOnlyList<string> failed,
        string[]? completed
    ) =>
        new(
            outcome,
            null,
            completed?.Length,
            1,
            Reached: true,
            FailedTestIds: failed,
            CompletedTestIds: completed
        );

    /// <summary>応答を得て worker が生きている run の判定</summary>
    internal static MutantVerdict Judge(
        WorkerResponse.RunCompleted response,
        RunExpectation expectation
    ) => RunEvidence.Judge(new WorkerExchange(response), workerExited: false, expectation);
}
