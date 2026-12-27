using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>変異対象の glob 範囲の検査</summary>
public sealed class MutationScopeFacts
{
    /// <summary>指定なしでの全 .cs の包含と obj/bin の除外</summary>
    [Test]
    public async Task Default_scope_includes_every_source_but_build_outputs()
    {
        var scope = MutationScope.FromPatterns([]);
        await Assert.That(scope.Includes("domain/Foo.cs")).IsTrue();
        await Assert.That(scope.Includes("obj/Debug/net10.0/Foo.g.cs")).IsFalse();
        await Assert.That(scope.Includes("bin/Debug/Foo.cs")).IsFalse();
    }

    /// <summary>Stryker 流の包含と `!` 除外の後勝ち</summary>
    [Test]
    public async Task Include_and_exclude_patterns_follow_last_match_wins()
    {
        var scope = MutationScope.FromPatterns([
            "domain/**/*.cs",
            "application/**/*.cs",
            "!domain/legacy/**",
        ]);
        await Assert.That(scope.Includes("domain/values/Money.cs")).IsTrue();
        await Assert.That(scope.Includes("application/UseCase.cs")).IsTrue();
        await Assert.That(scope.Includes("domain/legacy/Old.cs")).IsFalse();
        await Assert.That(scope.Includes("infrastructure/Db.cs")).IsFalse();
    }

    /// <summary>多数の位置に割り当てられる wildcard でも、末尾が一致しない path を除外すること</summary>
    [Test]
    public async Task Repeated_wildcards_match_without_a_backtracking_deadline()
    {
        var prefix = new string('a', 180);
        var scope = MutationScope.FromPatterns([
            string.Concat(Enumerable.Repeat("*a", 12)) + "*z.cs",
        ]);
        await Assert.That(scope.Includes(prefix + "x.cs")).IsFalse();
        await Assert.That(scope.Includes(prefix + "z.cs")).IsTrue();
    }

    /// <summary>`*` が directory 区切りを跨がないこと</summary>
    [Test]
    public async Task Single_star_does_not_cross_directories()
    {
        var scope = MutationScope.FromPatterns(["*/Mapper*.cs"]);
        await Assert.That(scope.Includes("composition/MapperA.cs")).IsTrue();
        await Assert.That(scope.Includes("composition/nested/MapperB.cs")).IsFalse();
    }

    /// <summary>`?` が directory 区切り以外の一文字にだけ合うこと</summary>
    [Test]
    public async Task Question_mark_matches_exactly_one_character_within_a_directory()
    {
        var scope = MutationScope.FromPatterns(["a?b.cs"]);
        await Assert.That(scope.Includes("axb.cs")).IsTrue();
        await Assert.That(scope.Includes("ab.cs")).IsFalse();
        await Assert.That(scope.Includes("a/b.cs")).IsFalse();
    }
}
