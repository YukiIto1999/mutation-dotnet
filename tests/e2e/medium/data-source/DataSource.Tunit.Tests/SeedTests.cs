using DataSource.Target;

namespace DataSource.Tunit.Tests;

/// <summary>Tunit で data source の列挙だけが通る値の検査</summary>
public sealed class SeedTests
{
    public static IEnumerable<int> Data() => [Seeds.First()];

    [Test, MethodDataSource(nameof(Data))]
    public async Task Seed_is_three(int value) => await Assert.That(value).IsEqualTo(3);
}
