using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>`--omit-ignored` の glob の解決と照合の、file system に触れない検査</summary>
public sealed class IgnoredOmissionsPatternFacts
{
    /// <summary>宣言が無ければどの path も省かないこと</summary>
    [Test]
    public async Task Nothing_is_omitted_without_a_declaration()
    {
        var omissions = IgnoredOmissions.From([], "/repo");

        await Assert.That(omissions.Patterns).IsEmpty();
        await Assert.That(omissions.Omits("/repo/bin/Tool.dll")).IsFalse();
        await Assert.That(omissions.Reaches("/repo/bin")).IsFalse();
    }

    /// <summary>先頭の `\` は絶対 path として拒み、末尾の区切りの `\` は受けること</summary>
    [Test]
    public async Task A_leading_backslash_is_absolute_and_a_trailing_one_is_not()
    {
        await Assert.That(IgnoredOmissions.Problem([@"\repo"])).Contains(@"'\repo'");
        await Assert.That(IgnoredOmissions.Problem([@"obj\"])).IsNull();
    }

    /// <summary>再利用の同一性に使う宣言を、指定の順と重複によらない昇順の列にすること</summary>
    [Test]
    public async Task Recorded_patterns_are_sorted_and_distinct()
    {
        var omissions = IgnoredOmissions.From(["obj", "bin", "obj/"], "/repo");

        await Assert.That(omissions.Patterns.SequenceEqual(["/repo/bin", "/repo/obj"])).IsTrue();
    }

    /// <summary>末尾に区切りを付けた glob も directory とその中に合い、root だけの glob は root のまま残ること</summary>
    [Test]
    public async Task A_trailing_separator_does_not_change_the_directory_named()
    {
        var omissions = IgnoredOmissions.From(["reports/"], "/repo");

        await Assert.That(omissions.Omits("/repo/reports")).IsTrue();
        await Assert.That(omissions.Omits("/repo/reports/a.json")).IsTrue();
        await Assert.That(IgnoredOmissions.From(["."], "/").Patterns.Single()).IsEqualTo("/");
    }

    /// <summary>宣言に届く directory を path の区画の単位で決め、名前の途中までの一致を含めないこと</summary>
    [Test]
    public async Task Only_directories_on_the_way_to_a_pattern_are_reached()
    {
        var literal = IgnoredOmissions.From(["reports/mutation"], "/repo");
        await Assert.That(literal.Reaches("/repo/reports")).IsTrue();
        await Assert.That(literal.Reaches("/repo/rep")).IsFalse();

        var wildcard = IgnoredOmissions.From(["a/*/bin"], "/repo");
        await Assert.That(wildcard.Reaches("/repo/a/x")).IsTrue();
        await Assert.That(wildcard.Reaches("/repo/b")).IsFalse();
    }
}
