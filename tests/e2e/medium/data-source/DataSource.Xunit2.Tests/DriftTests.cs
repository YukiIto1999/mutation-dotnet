using DataSource.Target;
using Xunit;

namespace DataSource.Xunit2.Tests;

/// <summary>class の全テストが共有する合計</summary>
public sealed class Drift
{
    /// <summary>テストが足した値の合計</summary>
    public int Total { get; set; }
}

/// <summary>Xunit2 で前のテストが class の fixture に残した値を後のテストで検査するテストクラス</summary>
public sealed class DriftTests(Drift drift) : IClassFixture<Drift>
{
    [Theory, InlineData(1), InlineData(2)]
    public void Drift_stays_zero(int round)
    {
        Assert.True(drift.Total == 0, $"round {round}");
        drift.Total += Seeds.Drift();
    }
}
