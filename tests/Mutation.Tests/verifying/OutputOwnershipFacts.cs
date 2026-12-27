using Mutation.Composition;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TUnit.Core;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>一つの出力先へ書く走行が、同時には一つだけであることの検査</summary>
public sealed class OutputOwnershipFacts : IDisposable
{
    /// <summary>この検査の走行の出力先</summary>
    private readonly string output = Path.Combine(
        Directory.CreateTempSubdirectory("mutation-output").FullName,
        "out"
    );

    /// <summary>使用中の出力先は、その path を示して断り、手放した後は前の走行の file が残っていても占有できること</summary>
    [Test]
    public async Task An_output_directory_serves_one_run_at_a_time()
    {
        using (Owned(OutputOwnership.Acquire(output)))
        {
            var refusal = Refusal(OutputOwnership.Acquire(output));

            await Assert.That(refusal?.Directory).IsEqualTo(output);
            await Assert.That(refusal?.Reason).IsNotEmpty();
        }

        await Assert.That(Directory.EnumerateFiles(output)).IsNotEmpty();
        using var next = Owned(OutputOwnership.Acquire(output));
    }

    /// <summary>変異検査と基準経路は同じ出力先を並べて使え、基準経路どうしは並べて使えないこと</summary>
    [Test]
    public async Task A_replay_shares_the_output_with_a_run_but_not_with_another_replay()
    {
        using var run = Owned(BuildCore.OwnOutput(output));
        using var replay = Owned(BuildReference.OwnOutput(output));

        await Assert.That(Refusal(BuildReference.OwnOutput(output))).IsNotNull();
    }

    /// <summary>出力先を作れなければ、例外でなく、占有できない理由を返すこと</summary>
    [Test]
    public async Task A_path_that_cannot_become_a_directory_is_refused()
    {
        await File.WriteAllTextAsync(output, "");

        await Assert.That(Refusal(OutputOwnership.Acquire(output))?.Directory).IsEqualTo(output);
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(Path.GetDirectoryName(output)!, recursive: true);

    /// <summary>得られるはずの占有</summary>
    /// <param name="acquired">占有の結果</param>
    /// <returns>破棄すると手放す占有</returns>
    private static IDisposable Owned(Result<IDisposable, PipelineFailure> acquired) =>
        acquired.IsFailed(out var failure, out var ownership)
            ? throw new InvalidOperationException(failure.Failure.ToString())
            : ownership;

    /// <summary>占有を断られた理由。占有できたなら不在</summary>
    /// <param name="acquired">占有の結果</param>
    /// <returns>断られた理由</returns>
    private static PipelineFailure.OutputUnavailable? Refusal(
        Result<IDisposable, PipelineFailure> acquired
    ) =>
        acquired.IsFailed(out var failure, out _)
            ? failure.Failure as PipelineFailure.OutputUnavailable
            : null;
}
