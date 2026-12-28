using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Processes;
using Mutation.Infrastructure.Reference;

namespace Mutation.Tests;

/// <summary>build の子 process の終わり方から、変異による compile の失敗と確かめ直す失敗を分けることの検査</summary>
public sealed class ReferenceBuildsFailureFacts
{
    /// <summary>終了コード 1 で全ての error を source の行に帰属できたときだけ、compile の失敗の段階にすること</summary>
    /// <param name="exitCode">build の終了コード</param>
    /// <param name="unattributed">error を source の行に帰属できなかった理由</param>
    /// <param name="stage">期待する段階</param>
    [Test]
    [Arguments(1, null, IReferenceBuilds.BuildStage)]
    [Arguments(1, "MSB6006", IReferenceBuilds.InfrastructureStage)]
    [Arguments(139, null, IReferenceBuilds.InfrastructureStage)]
    public async Task Only_an_attributed_rejection_is_a_compile_failure(
        int exitCode,
        string? unattributed,
        string stage
    )
    {
        var failure = ReferenceBuilds.Failure(Exit(exitCode), unattributed)!;

        await Assert.That(failure.Stage).IsEqualTo(stage);
        await Assert
            .That(failure.Detail)
            .StartsWith(unattributed ?? "終了コード")
            .And.EndsWith($"{exitCode}: tail");
    }

    /// <summary>期限を超えて止めた build は、終了コードが無くても、結果に載る名前で他の失敗と区別できること</summary>
    [Test]
    public async Task An_overrun_build_is_a_timeout()
    {
        var failure = ReferenceBuilds.Failure(
            Exit(null) with
            {
                Overrun = new Overrun.Deadline(),
            },
            null
        );

        await Assert.That(failure!.Stage).IsEqualTo("build-infrastructure-timeout");
    }

    /// <summary>終了コード 0 の build は失敗にしないこと</summary>
    [Test]
    public async Task A_passing_build_is_not_a_failure() =>
        await Assert.That(ReferenceBuilds.Failure(Exit(0), null)).IsNull();

    private static ChildExit Exit(int? code) => new(code, null, false, null, "tail", 1);
}
