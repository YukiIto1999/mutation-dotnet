using DataSource.Target;
using NUnit.Framework;

namespace DataSource.Nunit.Tests;

/// <summary>Nunit で前のテストが共有の instance に残した値の、後のテストでの検査</summary>
public sealed class DriftTests
{
    private int total;

    [TestCase(1), TestCase(2)]
    public void Drift_stays_zero(int round)
    {
        Assert.That(total, Is.Zero, $"round {round}");
        total += Seeds.Drift();
    }
}
