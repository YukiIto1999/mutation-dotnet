using DataSource.Target;
using Xunit;

namespace DataSource.Xunit2.Tests;

/// <summary>class の全テストが共有する準備</summary>
public sealed class Gate
{
    /// <summary>準備で読んだ値</summary>
    public int Value { get; } = Seeds.Gate();
}

/// <summary>collection の全テストが共有する準備</summary>
public sealed class SharedGate
{
    /// <summary>準備で読んだ値</summary>
    public int Value { get; } = Seeds.Shared();
}

/// <summary>共有の準備を持つ collection</summary>
[CollectionDefinition("shared")]
public sealed class SharedCollection : ICollectionFixture<SharedGate>;

/// <summary>Xunit2 で class と collection の fixture だけが通る値の検査</summary>
[Collection("shared")]
public sealed class HookTests(Gate gate, SharedGate shared) : IClassFixture<Gate>
{
    [Fact]
    public void A_unrelated() => Assert.Equal(2, 1 + 1);

    [Fact]
    public void Gate_is_42() => Assert.Equal(42, gate.Value);

    [Fact]
    public void Shared_is_52() => Assert.Equal(52, shared.Value);
}
