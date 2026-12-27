using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変異の選別の指定ごとに保存を分ける鍵の検査</summary>
public sealed class MutationSelectionFacts
{
    /// <summary>選んだ演算子の集合だけが違う指定も別の鍵になり、並びと重複は鍵を変えないこと</summary>
    [Test]
    public async Task Selected_operators_separate_the_generation_key_as_a_set()
    {
        var unrestricted = new MutationSelection([], null, false, [], []);
        var first = unrestricted with { Operators = ["A", "B"] };

        await Assert.That(unrestricted.GenerationKey).IsNull();
        await Assert.That(first.GenerationKey).IsNotNull();
        await Assert
            .That((unrestricted with { Operators = ["C"] }).GenerationKey)
            .IsNotEqualTo(first.GenerationKey);
        await Assert
            .That((unrestricted with { Operators = ["B", "A", "B"] }).GenerationKey)
            .IsEqualTo(first.GenerationKey);
    }
}
