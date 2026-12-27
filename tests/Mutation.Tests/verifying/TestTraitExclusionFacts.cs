using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>`--exclude-test-trait` の条件の構文と正規化の検査</summary>
public sealed class TestTraitExclusionFacts
{
    /// <summary>key が空の条件を、どの条件かを示して拒むこと</summary>
    /// <param name="pattern">利用者が渡す条件一つ</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("")]
    [Arguments(" ")]
    [Arguments("=Medium")]
    public async Task A_condition_without_a_key_is_refused(string pattern)
    {
        var problem = TestTraitExclusion.Problem(["Small", pattern, "=other"]);

        await Assert.That(problem).Contains($"'{pattern}'");
    }

    /// <summary>条件を一つも指定しないときだけ空の集合になること</summary>
    [Test]
    public async Task Only_a_set_without_conditions_is_empty()
    {
        await Assert.That(TestTraitExclusion.None.IsEmpty).IsTrue();
        await Assert.That(TestTraitExclusion.From([]).IsEmpty).IsTrue();
        await Assert.That(TestTraitExclusion.From(["Medium"]).IsEmpty).IsFalse();
    }

    /// <summary>条件の重複を除いて並べ、最初の `=` で key と value に分け、`=` の無い条件は key だけで一致させること</summary>
    [Test]
    public async Task Conditions_are_deduplicated_ordered_and_split_at_the_first_equals_sign()
    {
        var exclusion = TestTraitExclusion.From(["Size=a=b", "Medium", "Size=a=b", "Size="]);

        await Assert.That(string.Join('|', exclusion.Patterns)).IsEqualTo("Medium|Size=|Size=a=b");
        await Assert
            .That(
                string.Join(
                    '|',
                    exclusion.Conditions.Select(pair => $"{pair.Key}:{pair.Value ?? "*"}")
                )
            )
            .IsEqualTo("Medium:*|Size:|Size:a=b");
    }
}
