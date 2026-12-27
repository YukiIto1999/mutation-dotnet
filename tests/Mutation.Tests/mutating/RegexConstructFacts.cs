using System.Text.RegularExpressions;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>正規表現の構文の境界を読み違えず、構文ごとに決まった書き換えだけを作ることの検査</summary>
public sealed class RegexConstructFacts
{
    /// <summary>group の種類、量指定子、escape、anchor、文字クラスの書き換えの全件</summary>
    /// <param name="pattern">元の pattern</param>
    /// <param name="expected">書き換えの全件。空白で区切る</param>
    [Test]
    [Arguments("(?:ab)+", "(?:ab) (?:ab)+? (?:ab){0,} (?:ab){2,}")]
    [Arguments("(?<n>a)+", "(?<n>a) (?<n>a)+? (?<n>a){0,} (?<n>a){2,}")]
    [Arguments("(?'n'a)+", "(?'n'a) (?'n'a)+? (?'n'a){0,} (?'n'a){2,}")]
    [Arguments("(?<=a)b", "(?<!a)b")]
    [Arguments("(?<!a)b", "(?<=a)b")]
    [Arguments("(?!a)b", "(?=a)b")]
    [Arguments("(?i)a+", "(?i)a (?i)a+? (?i)a{0,} (?i)a{2,}")]
    [Arguments("(?im-s:a)?", "(?im-s:a) (?im-s:a)?? (?im-s:a){1,1} (?im-s:a){0,0} (?im-s:a){0,2}")]
    [Arguments("a*", "a a*? a{1,}")]
    [Arguments("b?", "b b?? b{1,1} b{0,0} b{0,2}")]
    [Arguments(@"^\x41\cC\u0042", @"\x41\cC\u0042")]
    [Arguments(@"\Aa\Bb\z", @"a\Bb\z \Aab\z \Aa\Bb")]
    [Arguments(@"\P{L}", @"\p{L}")]
    [Arguments(@"[\x41-\x5A]", @"[^\x41-\x5A] [\w\W]")]
    [Arguments(@"[\W\w]", @"[\w\w] [W\w] [\W\W] [\Ww] [^\W\w] [\w] [\W]")]
    [Arguments("^a{x}", "a{x}")]
    [Arguments("[^[a]", @"[[a] [\w\W] [^a] [^[]")]
    [Arguments(@"[a\p{L}]", @"[a\P{L}] [^a\p{L}] [\w\W] [\p{L}] [a]")]
    [Arguments(@"a\p{Lu}+", @"a\P{Lu}+ a\p{Lu} a\p{Lu}+? a\p{Lu}{0,} a\p{Lu}{2,}")]
    [Arguments("[a-]", @"[^a-] [\w\W] [-] [a]")]
    [Arguments(@"[\]-z]", @"[^\]-z] [\w\W]")]
    public async Task Each_construct_gets_exactly_its_own_rewrites(string pattern, string expected)
    {
        await Assert
            .That(RegexPatternMutations.Mutate(pattern, RegexOptions.None))
            .IsEquivalentTo(expected.Split(' '));
    }

    /// <summary>扱えない書式と option では、意味の分からない書き換えを作らないこと</summary>
    /// <param name="pattern">元の pattern</param>
    /// <param name="options">Regex へ渡す option</param>
    [Test]
    [Arguments("(?ix)^a # ignored +", RegexOptions.None)]
    [Arguments("^a+", RegexOptions.IgnorePatternWhitespace)]
    [Arguments("^a+", RegexOptions.ECMAScript)]
    [Arguments("a{1234567890}", RegexOptions.None)]
    [Arguments("^[a-z-[m]]", RegexOptions.None)]
    [Arguments("^[[:x:]]", RegexOptions.None)]
    [Arguments("(?=a)b", RegexOptions.NonBacktracking)]
    [Arguments(@"^a\0", RegexOptions.None)]
    [Arguments(@"^(a)\1", RegexOptions.None)]
    [Arguments(@"^(a)(b)(c)(d)(e)(f)(g)(h)(i)\9", RegexOptions.None)]
    public async Task Unreadable_patterns_yield_nothing(string pattern, RegexOptions options)
    {
        await Assert.That(RegexPatternMutations.Mutate(pattern, options)).IsEmpty();
    }
}
