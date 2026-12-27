using Frameworks.Target;

namespace Frameworks.Tunit.Tests;

/// <summary>TUnit での Calc の境界の検査</summary>
public sealed class BoundaryTests
{
    [Test]
    public async Task Above_boundary()
    {
        await Assert.That(Calc.Above(11)).IsTrue();
        await Assert.That(Calc.Above(10)).IsFalse();
        await Assert.That(Calc.Above(5)).IsFalse();
    }
}
