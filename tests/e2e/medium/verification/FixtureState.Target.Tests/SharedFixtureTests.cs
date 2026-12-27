using FixtureState.Target;
using NUnit.Framework;

namespace FixtureState.Target.Tests;

/// <summary>同一 fixture の別テストにまたがる状態の観測</summary>
[NonParallelizable]
public sealed class SharedFixtureTests
{
    /// <summary>一つ目のテストが変更する fixture instance の状態</summary>
    private int counter;

    /// <summary>二つ目のテストへの状態の引き継ぎ</summary>
    [Test, Order(1)]
    public void Advance() => counter++;

    /// <summary>単独実行と同じ fixture での順序付き実行を区別する検査</summary>
    [Test, Order(2)]
    public void CheckCounter()
    {
        var expected =
            Environment.GetEnvironmentVariable("MUTATION_FIXTURE_STATE") == "original-fail" ? 0 : 1;
        Assert.That(Arithmetic.Identity(counter), Is.EqualTo(expected));
    }
}
