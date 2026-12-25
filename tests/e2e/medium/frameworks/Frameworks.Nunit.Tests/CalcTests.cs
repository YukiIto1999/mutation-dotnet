using Frameworks.Target;
using NUnit.Framework;

namespace Frameworks.Nunit.Tests;

/// <summary>NUnit での Calc の検査</summary>
public sealed class CalcTests
{
    [Test]
    public void Add_sums()
    {
        Assert.That(Calc.Add(2, 3), Is.EqualTo(5));
        Assert.That(Calc.Add(0, 1), Is.EqualTo(1));
    }

    [Test]
    public void Add_commutes() => Assert.That(Calc.Add(3, 2), Is.EqualTo(Calc.Add(2, 3)));
}
