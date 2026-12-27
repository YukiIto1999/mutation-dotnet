using Frameworks.Target;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frameworks.Mstest.Tests;

/// <summary>MSTest での Calc の境界の検査</summary>
[TestClass]
public sealed class BoundaryTests
{
    [TestMethod]
    public void Above_boundary()
    {
        Assert.IsTrue(Calc.Above(11));
        Assert.IsFalse(Calc.Above(10));
        Assert.IsFalse(Calc.Above(5));
    }
}
