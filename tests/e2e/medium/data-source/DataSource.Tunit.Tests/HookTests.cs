using DataSource.Target;

namespace DataSource.Tunit.Tests;

/// <summary>Tunit で class と assembly の hook だけが通る値を最初でないテストで検査するテストクラス</summary>
public sealed class HookTests
{
    private static int gate;
    private static int shared;

    [Before(Assembly)]
    public static void OpenShared() => shared = Seeds.Shared();

    [Before(Class)]
    public static void OpenGate() => gate = Seeds.Gate();

    [Test, NotInParallel(Order = 1)]
    public async Task A_unrelated() => await Assert.That(1 + 1).IsEqualTo(2);

    [Test, NotInParallel(Order = 2)]
    public async Task Gate_is_42() => await Assert.That(gate).IsEqualTo(42);

    [Test, NotInParallel(Order = 3)]
    public async Task Shared_is_52() => await Assert.That(shared).IsEqualTo(52);
}
