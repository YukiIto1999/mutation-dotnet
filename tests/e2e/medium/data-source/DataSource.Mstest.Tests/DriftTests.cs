using DataSource.Target;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataSource.Mstest.Tests;

/// <summary>Mstest で前のテストが class の初期化で作った object に残した値を後のテストで検査するテストクラス</summary>
[TestClass]
public sealed class DriftTests
{
    private static int[] total = [];

    [ClassInitialize]
    public static void Open(TestContext context) => total = [0];

    [TestMethod, DataRow(1), DataRow(2)]
    public void Drift_stays_zero(int round)
    {
        Assert.AreEqual(0, total[0], $"round {round}");
        total[0] += Seeds.Drift();
    }
}
