using DataSource.Target;
using NUnit.Framework;

namespace DataSource.Nunit.Tests;

/// <summary>Nunit で data source の列挙だけが通る値の検査</summary>
public sealed class SeedTests
{
    public static IEnumerable<int> Data => [Seeds.First()];

    [TestCaseSource(nameof(Data))]
    public void Seed_is_three(int value) => Assert.That(value, Is.EqualTo(3));

    [Test]
    public void Unrelated() => Assert.That(1 + 1, Is.EqualTo(2));
}
