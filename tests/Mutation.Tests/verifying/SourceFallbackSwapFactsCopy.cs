using Mutation.Domain;

namespace Mutation.Tests;

public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>元の bytes のままの写しで元の全テストが成功しなければ、写しの場所のせいで失敗するテストを検出と数えず、理由を添えて増分 build へ回すこと</summary>
    /// <param name="control">元の bytes のままの写しでの実行の結末</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments(nameof(NativeTestCompletion.TimedOut))]
    [Arguments(nameof(NativeTestCompletion.TestsFailed))]
    [Arguments(nameof(NativeTestCompletion.Abnormal))]
    [Arguments(Runs.OtherRoster)]
    public async Task A_copy_whose_original_tests_do_not_pass_judges_nothing(string control)
    {
        using var stage = new Stage(("kill", null), ("survive", null));
        stage.Runs.Displaced = control;

        await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original]);
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        var routed = stage.Routed!;
        await Assert
            .That((routed.Swapped, routed.Rebuilt.Sum(reason => reason.Count)))
            .IsEqualTo((0, 2));
        await Assert.That(stage.Beside).IsEmpty();
    }

    /// <summary>元の全テストが成功しない写しが一つでもあれば、その写しで走る変異だけを検出と数えないよう、差し替えで判定しないこと</summary>
    /// <param name="lane">元の全テストが失敗する写しの名前の末尾</param>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    [Arguments("-0")]
    [Arguments("-1")]
    public async Task One_copy_whose_original_tests_fail_judges_nothing(string lane)
    {
        using var stage = new Stage(("kill", null), ("survive", null)) { Lanes = 2 };
        stage.Runs.Displaced = nameof(NativeTestCompletion.TestsFailed);
        stage.Runs.DisplacedLane = lane;

        await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEquivalentTo([Runs.Original, Runs.Original]);
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        await Assert.That(stage.Routed!.Swapped).IsEqualTo(0);
        await Assert.That(stage.Beside).IsEmpty();
    }

    /// <summary>配備済みのテスト出力を写せなければ、差し替えずに理由を添えて増分 build へ回すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_original_that_cannot_be_copied_is_never_swapped()
    {
        using var stage = new Stage(("kill", null));
        Directory.Delete(stage.Deployed, recursive: true);

        await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEmpty();
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        await Assert
            .That(stage.Routed!.Rebuilt.Single().Reason)
            .StartsWith("配備済みのテスト出力の隣に写しを作れない");
        await Assert.That(stage.Beside).IsEmpty();
    }
}
