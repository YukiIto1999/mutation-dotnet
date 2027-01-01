using DataSource.Target;
using NUnit.Framework;

namespace DataSource.Nunit.Tests;

/// <summary>namespace の全テストの前に一度だけ走る準備</summary>
[SetUpFixture]
public sealed class SharedSetup
{
    /// <summary>準備で読んだ値</summary>
    public static int Shared { get; private set; }

    [OneTimeSetUp]
    public void Open() => Shared = Seeds.Shared();
}

/// <summary>Nunit で class と namespace の準備だけが通る値を最初でないテストで検査するテストクラス</summary>
public sealed class HookTests
{
    private int gate;

    [OneTimeSetUp]
    public void OpenGate() => gate = Seeds.Gate();

    [Test, Order(1)]
    public void A_unrelated() => Assert.That(1 + 1, Is.EqualTo(2));

    [Test, Order(2)]
    public void Gate_is_42() => Assert.That(gate, Is.EqualTo(42));

    [Test, Order(3)]
    public void Shared_is_52() => Assert.That(SharedSetup.Shared, Is.EqualTo(52));
}
