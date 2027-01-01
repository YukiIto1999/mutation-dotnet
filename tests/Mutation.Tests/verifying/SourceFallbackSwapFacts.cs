using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>単体ソースの候補を配備済みのテスト出力の対象 assembly の差し替えで判定するか増分 build へ回すかの検査</summary>
/// <remarks>
/// 検査器が書いた assembly の中身で決まる代役の worker の実行の結末
/// "kill" は元の名簿のテストの失敗
/// "added" は変異で増えたテストだけの失敗
/// "survive" は全テストの成功
/// "hang" は必ず期限を超える実行
/// "cancel" は止められる実行
/// "vanish" は元のテストの代わりに増えたテストだけの成功
/// "slow" は渡された予算が所要に足りる場合の失敗の観測
/// "bloat" は必ず常駐メモリの上限を超える実行
/// "tight" は課された上限が使用量に足りる場合の失敗の観測
/// 元の bytes ("original") は対照の結末
/// </remarks>
public sealed partial class SourceFallbackSwapFacts
{
    /// <summary>元の名簿の唯一のテストの識別子</summary>
    private const string TestId = "test-0";

    /// <summary>
    /// 変わる assembly を検査器が全て書いた編集は build を使わずに差し替えで検出と生存を判定し前の変異の assembly と pdb を次の変異に残さないこと
    /// 変異で増えたテストによる検出は元の名簿に無いそのテストの表示名を添えること
    /// </summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_edit_with_every_changed_assembly_written_is_judged_by_swapping_without_a_build()
    {
        using var stage = new Stage(
            ("kill", "kill-pdb"),
            ("survive", null),
            ("added", "added-pdb")
        );

        var result = await stage.CompleteAsync();

        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(new MutantVerdict.Killed(TestId));
        await Assert.That(result.Verdicts[new MutantId(2)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(result.Verdicts[new MutantId(3)])
            .IsEqualTo(new MutantVerdict.Killed(Runs.AddedId) { KillerName = Runs.AddedName });
        await Assert
            .That(stage.Settled.ToDictionary(entry => entry.Id, entry => entry.Verdict))
            .IsEquivalentTo(result.Verdicts);
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(0);
        await Assert.That(stage.Builds.Built).IsEqualTo(0);
        await Assert
            .That(stage.Runs.Seen)
            .IsEquivalentTo([
                Runs.Original,
                ("kill", "kill-pdb"),
                ("survive", "original-pdb"),
                ("added", "added-pdb"),
            ]);
        await Assert
            .That(stage.Progress)
            .IsEquivalentTo(
                new RunProgress[]
                {
                    new RunProgress.SourceProbed(1, 3),
                    new RunProgress.SourceProbed(2, 3),
                    new RunProgress.SourceProbed(3, 3),
                    new RunProgress.SourceSwapped(1, 3),
                    new RunProgress.SourceSwapped(2, 3),
                    new RunProgress.SourceSwapped(3, 3),
                }
            );
        await Assert
            .That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.dll")))
            .IsEqualTo("original");
        await Assert
            .That(await File.ReadAllTextAsync(Path.Combine(stage.Deployed, "Target.pdb")))
            .IsEqualTo("original-pdb");
        await Assert.That(stage.Beside).IsEmpty();
    }

    /// <summary>作り直した利用側を含む全ての assembly を配備された全ての場所で差し替えてテストが書いた file を次の変異に残さないこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task Every_mutant_runs_against_the_deployed_output_with_only_its_own_assemblies_replaced()
    {
        using var stage = new Stage(("survive", null), ("kill", null)) { Consumer = "rebuilt" };
        stage.Runs.Litters = true;

        var result = await stage.CompleteAsync();

        await Assert.That(result.Verdicts[new MutantId(1)]).IsEqualTo(new MutantVerdict.Survived());
        await Assert
            .That(result.Verdicts[new MutantId(2)])
            .IsEqualTo(new MutantVerdict.Killed(TestId));
        await Assert.That(stage.Runs.Lanes.Count).IsEqualTo(3);
        foreach (var assembly in new[] { "survive", "kill" })
        {
            await Assert
                .That(stage.Runs.Lanes)
                .Contains(
                    string.Join(
                        '\n',
                        "Consumer.dll=rebuilt",
                        "Target.dll=" + assembly,
                        "Target.pdb=original-pdb",
                        "Tests.dll=tests",
                        "data/input.txt=input",
                        "plugins/Consumer.dll=rebuilt"
                    )
                );
        }
    }

    /// <summary>変わる assembly を全ては書けなかった編集は差し替えずに候補群の増分 build へ回すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_edit_without_every_changed_assembly_goes_to_the_incremental_build()
    {
        using var stage = new Stage(("kill", null));
        stage.Builds.Incomplete =
            "csc の後の task Exec (StampAssembly) が対象の中間 assembly を受け取る";

        var result = await stage.CompleteAsync();

        await Assert.That(stage.Runs.Seen).IsEmpty();
        await Assert.That(stage.Workspaces.Prepared).IsEqualTo(1);
        await Assert
            .That(stage.Progress)
            .IsEquivalentTo(
                new RunProgress[]
                {
                    new RunProgress.SourceProbed(1, 1),
                    new RunProgress.SourceRebuilt(1, 1),
                }
            );
        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(
                new MutantVerdict.Unjudged(
                    new UnjudgedCause.RunnerFailure($"{Workspaces.Stage}: {Workspaces.Detail}")
                )
            );
    }

    /// <summary>止められた変異の実行からは判定も検出の行も作らないこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task A_cancelled_swap_is_left_unjudged()
    {
        using var stage = new Stage(("cancel", null));

        var result = await stage.CompleteAsync();

        await Assert
            .That(result.Verdicts[new MutantId(1)])
            .IsEqualTo(new MutantVerdict.Unjudged(new UnjudgedCause.Interrupted()));
        await Assert.That(result.Detections).IsEmpty();
    }

    /// <summary>変異で消えた元のテストを検出の行に未完了として残すこと</summary>
    /// <returns>判定を待つ非同期検査</returns>
    [Test]
    public async Task An_original_test_the_mutant_removed_is_recorded_as_not_run()
    {
        using var stage = new Stage(("vanish", null), ("kill", null), ("survive", null));

        var result = await stage.CompleteAsync();

        await Assert
            .That(
                Enumerable
                    .Range(1, 3)
                    .Select(id => result.Detections[new MutantId(id)])
                    .Select(row => (row.Planned.Count, row.Failed.Count, row.NotRun.Count))
            )
            .IsEquivalentTo(
                [(1, 0, 1), (1, 1, 0), (1, 0, 0)],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }
}
