using DataSource.Target;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataSource.Mstest.Tests;

/// <summary>Mstest で class と assembly の初期化だけが通る値の、最初でないテストでの検査</summary>
[TestClass]
public sealed class HookTests
{
    private static int gate;
    private static int shared;

    [AssemblyInitialize]
    public static void OpenShared(TestContext context) => shared = Seeds.Shared();

    [ClassInitialize]
    public static void OpenGate(TestContext context) => gate = Seeds.Gate();

    [TestMethod]
    public void A_unrelated() => Assert.AreEqual(2, 1 + 1);

    [TestMethod]
    public void Gate_is_42() => Assert.AreEqual(42, gate);

    [TestMethod]
    public void Shared_is_52() => Assert.AreEqual(52, shared);
}
