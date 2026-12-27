extern alias mutationWorker;

using mutationWorker::Mutation.Protocol;
using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>証明付き共有実行の単位を走らせる順の検査</summary>
public sealed class WalkOrderFacts
{
    /// <summary>単位の境目をまたいで並ぶテスト。識別子の先頭の文字が単位の名前</summary>
    private static readonly string[] Ids = ["a1", "b1", "a2", "c1", "b2"];

    /// <summary>一件だけ短いテストのある単位を先にせず、所要時間の合計の短い単位から並べ、単位の中は要求の順を保つこと</summary>
    [Test]
    public async Task Units_run_from_the_shortest_total_and_keep_the_requested_order_inside()
    {
        var units = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(Ids, [1, 5, 90, 20, 5]),
            UnitKeys.Fixed(id => id[..1])
        );

        await Assert.That(Text(units)).IsEqualTo("b1,b2 c1 a1,a2");
    }

    /// <summary>所要時間が同じ単位と、所要時間の無い要求では、要求での最初の出現の順に並べること</summary>
    [Test]
    public async Task Ties_and_requests_without_costs_keep_the_first_appearance()
    {
        var tied = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(Ids, [4, 2, 0, 1, 2]),
            UnitKeys.Fixed(id => id[..1])
        );
        var unmeasured = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(Ids),
            UnitKeys.Fixed(id => id[..1])
        );

        await Assert.That(Text(tied)).IsEqualTo("c1 a1,a2 b1,b2");
        await Assert.That(Text(unmeasured)).IsEqualTo("a1,a2 b1,b2 c1");
    }

    /// <summary>短いテストは束ねてよい範囲の中だけで上限まで束ね、長いテストは一件で一つの単位にし、束ねた単位の中は要求の順を保つこと</summary>
    [Test]
    public async Task Short_tests_share_a_unit_within_their_range_up_to_the_limit()
    {
        string[] ids = ["a1", "a2", "a3", "a4", "b1", "b2"];
        var units = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(ids, [70, 5000, 20, 40, 1, 1]),
            new UnitKeys(id => id, id => id[..1], [])
        );

        await Assert.That(Text(units)).IsEqualTo("b1,b2 a3,a4 a1 a2");
    }

    /// <summary>短い一件をほかの method のテストと束ねず、基盤が続けて走らせる method と class のテストの間に、ほかのテストを挟まないこと</summary>
    /// <remarks>識別子の先頭の文字が class、次の文字が method の名前</remarks>
    [Test]
    public async Task Blocks_the_framework_keeps_together_stay_contiguous()
    {
        string[] ids = ["ar1", "ar2", "ap", "ac", "bx", "by"];
        var units = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(ids, [42, 90, 46, 110, 1, 5000]),
            new UnitKeys(id => id, id => id[..1], [id => id[..1], id => id[..2]])
        );

        await Assert.That(Text(units)).IsEqualTo("ap ac ar1 ar2 bx by");
    }

    /// <summary>短い method は、method を分けずに束ねること</summary>
    [Test]
    public async Task Short_methods_are_packed_whole()
    {
        string[] ids = ["ar1", "ap", "ar2", "ac"];
        var units = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(ids, [35, 20, 60, 70]),
            new UnitKeys(id => id, id => id[..1], [id => id[..1], id => id[..2]])
        );

        await Assert.That(Text(units)).IsEqualTo("ap,ac ar1,ar2");
    }

    /// <summary>分けられない範囲が method と class をまたげば、またいだ範囲を一つの単位と一つの続きにすること</summary>
    [Test]
    public async Task Merged_keys_never_split_a_scope()
    {
        string[] ids = ["ar", "ap", "br", "bp", "cr"];
        var keys = UnitKeys.Merged(
            ids,
            id => id is "ap" or "br" ? ["scope"] : [],
            id => id,
            [id => id[..1], id => id]
        );

        await Assert
            .That(
                Text(
                    WalkOrder.Arrange(
                        new WorkerRequest.SerialControl(ids, [500, 400, 300, 1, 900]),
                        keys
                    )
                )
            )
            .IsEqualTo("cr bp ar ap,br");
    }

    /// <summary>所要時間の無い要求では、束ねてよい範囲の全テストを一つの単位にすること</summary>
    [Test]
    public async Task Requests_without_costs_use_the_largest_units()
    {
        var units = WalkOrder.Arrange(
            new WorkerRequest.SerialControl(Ids),
            new UnitKeys(id => id, id => id[..1], [])
        );

        await Assert.That(Text(units)).IsEqualTo("a1,a2 b1,b2 c1");
    }

    /// <summary>二つの範囲に属するテストが両方の範囲の単位をつなぎ、併合した単位の全テストが同じ名前になること</summary>
    [Test]
    public async Task Merge_joins_scopes_transitively()
    {
        string[] ids = ["a1", "b1", "c1", "d1", "c2"];
        var scopes = new Dictionary<string, string[]>
        {
            ["a1"] = ["x"],
            ["b1"] = ["y"],
            ["c1"] = ["x", "y"],
        };
        var key = WalkOrder.Merge(ids, id => id[..1], id => scopes.GetValueOrDefault(id, []));

        await Assert
            .That(
                Text(WalkOrder.Arrange(new WorkerRequest.SerialControl(ids), UnitKeys.Fixed(key)))
            )
            .IsEqualTo("a1,b1,c1,c2 d1");
    }

    /// <summary>どの範囲にも属さないテストの単位は、併合しても元の単位のままであること</summary>
    [Test]
    public async Task Merge_without_scopes_keeps_the_units()
    {
        var key = WalkOrder.Merge(Ids, id => id[..1], _ => []);

        await Assert
            .That(
                Text(WalkOrder.Arrange(new WorkerRequest.SerialControl(Ids), UnitKeys.Fixed(key)))
            )
            .IsEqualTo("a1,a2 b1,b2 c1");
    }

    /// <summary>単位を空白で、単位の中のテストを読点で区切った並び</summary>
    private static string Text(IReadOnlyList<IReadOnlyList<string>> units) =>
        string.Join(' ', units.Select(unit => string.Join(',', unit)));
}
