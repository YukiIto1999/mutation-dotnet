using DataSource.Target;
using Xunit;

namespace DataSource.Xunit3.Tests;

/// <summary>Xunit3 で data source の列挙だけが通る値の検査</summary>
public sealed class SeedTests
{
    public static IEnumerable<object[]> Data =>
        [
            [Seeds.First()],
        ];

    [Theory, MemberData(nameof(Data))]
    public void Seed_is_three(int value) => Assert.Equal(3, value);

    [Fact]
    public void Unrelated() => Assert.Equal(2, 1 + 1);
}
