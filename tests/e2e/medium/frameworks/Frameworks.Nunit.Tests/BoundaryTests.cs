using Frameworks.Target;
using NUnit.Framework;

namespace Frameworks.Nunit.Tests;

/// <summary>NUnit での Calc の境界の検査</summary>
public sealed class BoundaryTests
{
    [Test]
    public void Above_boundary()
    {
        Assert.That(Calc.Above(11), Is.True);
        Assert.That(Calc.Above(10), Is.False);
        Assert.That(Calc.Above(5), Is.False);
    }
}
