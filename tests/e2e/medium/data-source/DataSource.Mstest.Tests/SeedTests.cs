using DataSource.Target;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataSource.Mstest.Tests;

/// <summary>Mstest で data source の列挙だけが通る値の検査</summary>
[TestClass]
public sealed class SeedTests
{
    public static IEnumerable<object[]> Data =>
        [
            [Seeds.First()],
        ];

    [TestMethod, DynamicData(nameof(Data))]
    public void Seed_is_three(int value) => Assert.AreEqual(3, value);

    [TestMethod]
    public void Unrelated() => Assert.AreEqual(2, 1 + 1);
}
