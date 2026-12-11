extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>テストの一意識別子の一意性と要求の選択の検査</summary>
public sealed class TestSelectionFacts
{
    /// <summary>一意な識別子の発見順の列</summary>
    private static readonly string[] UniqueIds = ["b", "a", "c"];

    /// <summary>同じ識別子を二件含む発見順の列</summary>
    private static readonly string[] DuplicatedIds = ["only", "other", "only"];

    /// <summary>空の識別子を含む発見順の列</summary>
    private static readonly string[] BlankIds = ["a", ""];

    /// <summary>発見した識別子が一意なら発見順の列と索引になること</summary>
    [Test]
    public async Task Unique_ids_are_indexed_in_discovery_order()
    {
        var (order, byId) = TestSelection.Index(UniqueIds, id => id);

        await Assert.That(string.Join(',', order)).IsEqualTo("b,a,c");
        await Assert.That(byId.Count).IsEqualTo(3);
    }

    /// <summary>同じ識別子を持つテストがあれば、どれかを黙って捨てずに発見を失敗させること</summary>
    [Test]
    public async Task Duplicate_discovered_ids_fail_discovery()
    {
        var error = Capture(() => TestSelection.Index(DuplicatedIds, id => id));

        await Assert.That(error?.Message.Contains("only", StringComparison.Ordinal) ?? false).IsTrue();
    }

    /// <summary>空の識別子のテストがあれば発見を失敗させること</summary>
    [Test]
    public async Task Blank_discovered_id_fails_discovery()
    {
        await Assert.That(Capture(() => TestSelection.Index(BlankIds, id => id))).IsNotNull();
    }

    /// <summary>空・重複・未知の要求に理由が付き、正しい要求には付かないこと</summary>
    [Test]
    public async Task Empty_duplicate_and_unknown_requests_are_refused()
    {
        var known = new HashSet<string>(["a", "b"], StringComparer.Ordinal);

        await Assert.That(TestSelection.Problem([], known.Contains)).IsNotNull();
        await Assert.That(TestSelection.Problem(["a", "a"], known.Contains)).IsNotNull();
        await Assert.That(TestSelection.Problem(["a", "x"], known.Contains)).IsNotNull();
        await Assert.That(TestSelection.Problem(["b", "a"], known.Contains)).IsNull();
    }

    /// <summary>例外の捕捉。投げなければ不在</summary>
    private static InvalidOperationException? Capture(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }
}
