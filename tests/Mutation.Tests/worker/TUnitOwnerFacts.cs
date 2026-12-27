extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>TUnit の実行文脈から読むテストの持ち主の検査</summary>
/// <remarks>この test project 自身が TUnit で走るため、hook と本体の中で実物の TestContext.Current を読む</remarks>
public sealed class TUnitOwnerFacts
{
    /// <summary>Before(Class) の hook の中で読んだ持ち主。hook が走らなければ印のまま</summary>
    private static string? classHookOwner = NotRead;

    /// <summary>hook がまだ持ち主を読んでいない印</summary>
    private const string NotRead = "(not read)";

    /// <summary>この test assembly の TUnit への束縛から作る持ち主の読み取り</summary>
    private static Func<string?> Owner() =>
        TUnitRoster.Bind(typeof(TUnitOwnerFacts).Assembly)?.BindOwner()
        ?? throw new InvalidOperationException("TUnit の持ち主を読めない");

    /// <summary>class の最初のテストの前に一度走る hook での持ち主の読み取り</summary>
    [Before(Class)]
    public static void ReadOwnerInClassHook() => classHookOwner = Owner()();

    /// <summary>Before(Class) の hook の到達を、TestContext.Current が指す最初のテストに帰属させず、持ち主なしにすること</summary>
    [Test]
    public async Task A_class_hook_has_no_owner_even_though_the_first_test_context_is_current()
    {
        await Assert.That(classHookOwner).IsNull();
    }

    /// <summary>テストの本体の中では、走っているテストの UID を持ち主にすること</summary>
    [Test]
    public async Task A_test_body_is_owned_by_the_running_test()
    {
        var expected = TestContext.Current!.Metadata.TestDetails.TestId;

        await Assert.That(Owner()()).IsEqualTo(expected);
    }
}
