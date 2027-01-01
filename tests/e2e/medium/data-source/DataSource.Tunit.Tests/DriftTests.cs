using DataSource.Target;

namespace DataSource.Tunit.Tests;

/// <summary>class の全テストが共有する合計</summary>
public sealed class Drift
{
    /// <summary>テストが足した値の合計</summary>
    public int Total { get; set; }
}

/// <summary>Tunit で前のテストが class で共有する data source の object に残した値を後のテストで検査するテストクラス</summary>
[NotInParallel]
public sealed class DriftTests
{
    [ClassDataSource<Drift>(Shared = SharedType.PerClass)]
    public required Drift Drift { get; init; }

    [Test, Arguments(1), Arguments(2)]
    public async Task Drift_stays_zero(int round)
    {
        await Assert.That(Drift.Total).IsEqualTo(0).Because($"round {round}");
        Drift.Total += Seeds.Drift();
    }
}
