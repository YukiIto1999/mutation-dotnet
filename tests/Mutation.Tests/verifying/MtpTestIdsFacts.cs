using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>native TRX に実際に表れた UID と、同じ testId に見える別の要求の区別</summary>
public sealed class MtpTestIdsFacts
{
    /// <summary>Tec の独立した native 実行で発見した UID</summary>
    private const string Uid = "Tec.Core.Assigning.Tests.OrderAssigning.1.1.Handing_an_order_to_a_member_stacks_who_holds_it_and_the_day_it_was_handed.1.1.0";

    /// <summary>このテストの native TRX の testId</summary>
    private const string Trx = "64aa9b94-f0ae-c1b4-efa5-4722f7a6d6ce";

    /// <summary>表示名に依存しない native TRX の識別子との一致</summary>
    [Test]
    public async Task Textual_uid_matches_the_native_report()
    {
        var result = MtpTestIds.Map(typeof(MtpTestIdsFacts).Assembly.Location, [Uid]);
        await Assert.That(result.Match(ids => ids.Count == 1 && ids.ContainsKey(Trx), _ => false)).IsTrue();
    }

    /// <summary>別の要求と同じ証拠になる UID と、runner が変換する引数の拒否</summary>
    [Test]
    public async Task Ambiguous_or_rewritten_uids_have_no_proved_selection()
    {
        foreach (var other in new[] { Trx, Uid, "@test.rsp", "--help", " trim", "'quoted'", "a\0b", "a\uD800" })
        {
            var result = MtpTestIds.Map(typeof(MtpTestIdsFacts).Assembly.Location, [Uid, other]);
            await Assert.That(result.Match(_ => "accepted", failure => failure.Stage)).IsEqualTo("uid-evidence");
        }
    }
}
