using DataSource.Target;

namespace DataSource.Tunit.Tests;

/// <summary>Tunit で data source の列挙だけが通る値の検査</summary>
public sealed class SeedTests
{
    private static int gate;

    public static IEnumerable<int> Data() => [Seeds.First()];

    [Before(Class)]
    public static void OpenGate() => gate = Seeds.Gate();

    [Test, MethodDataSource(nameof(Data))]
    public async Task Seed_is_three(int value) => await Assert.That(value).IsEqualTo(3);

    [Test]
    public async Task Gate_is_42() => await Assert.That(gate).IsEqualTo(42);
}
