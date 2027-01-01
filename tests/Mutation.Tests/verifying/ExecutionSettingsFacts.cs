using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>実行と判定の制御の検証と報告に書く方式の名前の検査</summary>
public sealed class ExecutionSettingsFacts
{
    /// <summary>方式とテストの順序の指定ごとに再利用の照合と報告に使う名前が決まること</summary>
    [Test]
    public async Task Each_policy_has_its_recorded_name()
    {
        var review = new ExecutionSettings(1, false, false, false, VerificationMode.Review);

        await Assert.That(new ExecutionSettings(1, false, false, false).Policy).IsEqualTo("strict");
        await Assert.That(review.Policy).IsEqualTo("review");
        await Assert.That((review with { Recheck = true }).Policy).IsEqualTo("review+recheck");
        await Assert
            .That(
                new ExecutionSettings(
                    1,
                    false,
                    false,
                    false,
                    VerificationMode.Review,
                    PriorKillersFirst: true
                ).Policy
            )
            .IsEqualTo("review+prior-killers-first");
    }

    /// <summary>渡された値を示して定義のない方式を拒むこと</summary>
    [Test]
    public async Task An_undefined_mode_is_rejected_with_its_value()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            _ = new ExecutionSettings(1, false, false, false, (VerificationMode)99)
        );
        await Assert.That(error.Message).Contains("99");
    }

    /// <summary>strict で前回の検出テストを先に回す指定があれば使える方式を示してその指定を拒むこと</summary>
    [Test]
    public async Task Prior_killers_first_outside_review_names_the_mode_that_accepts_it()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            _ = new ExecutionSettings(1, false, false, false, PriorKillersFirst: true)
        );
        await Assert.That(error.Message).Contains("review");
    }

    /// <summary>strict の同時検査数は 1 から受け付けて 0 は下限を示して拒むこと</summary>
    [Test]
    public async Task Strict_concurrency_starts_at_one()
    {
        var settings = new ExecutionSettings(1, false, false, false);

        await Assert.That((settings with { StrictConcurrency = 1 }).StrictConcurrency).IsEqualTo(1);
        await Assert.That((settings with { StrictConcurrency = 2 }).StrictConcurrency).IsEqualTo(2);
        var error = Assert.Throws<ArgumentException>(() =>
            _ = settings with { StrictConcurrency = 0 }
        );
        await Assert.That(error.Message).Contains("1");
    }
}
