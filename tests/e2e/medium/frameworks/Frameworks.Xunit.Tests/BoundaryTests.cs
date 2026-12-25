using Frameworks.Target;
using Xunit;

namespace Frameworks.Xunit.Tests;

/// <summary>xunit での Calc の境界の検査</summary>
public sealed class BoundaryTests
{
    [Fact]
    public void Above_boundary()
    {
        Assert.True(Calc.Above(11));
        Assert.False(Calc.Above(10));
        Assert.False(Calc.Above(5));
    }
}
