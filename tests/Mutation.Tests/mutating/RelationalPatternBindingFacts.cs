using Microsoft.CodeAnalysis;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>関係 pattern の交換を compiler の束縛に照らして過不足なく生成することの検査</summary>
public sealed class RelationalPatternBindingFacts
{
    /// <summary>
    /// 生成した交換は全て compile できること
    /// 届く値の変わらない境界の交換と網羅性を失う交換だけを省くこと
    /// </summary>
    /// <param name="member">関係 pattern を含む member</param>
    /// <param name="expected">生成されるべき交換の置換を昇順に ; で連結した値</param>
    [Test]
    [Arguments("int M(uint v) => v switch { > 0 => 1, _ => 0 };", "")]
    [Arguments("int M(byte v) => v switch { >= 255 => 1, _ => 0 };", "")]
    [Arguments("int M(int v) => v switch { >= int.MaxValue => 1, _ => 0 };", "")]
    [Arguments("int M(long v) => v switch { <= long.MinValue => 1, _ => 0 };", "> long.MinValue")]
    [Arguments("int M(ulong v) => v switch { > 10UL => 1, _ => 0 };", "< 10UL;>= 10UL")]
    [Arguments("int M(double v) => v switch { > 1.5 => 1, _ => 0 };", "< 1.5;>= 1.5")]
    [Arguments("int M(int v) => v switch { 0 => 0, > 0 => 1, _ => 2 };", "< 0")]
    [Arguments("int M(int v, bool w) => v switch { 0 when w => 0, > 0 => 1, _ => 2 };", "< 0;>= 0")]
    [Arguments(
        "int M(object v) => v switch { string { Length: 3 } => 0, string { Length: > 3 and < 9 } => 1, _ => 2 };",
        "< 3;<= 9;>= 9"
    )]
    [Arguments("int M(int v) => v switch { < 0 => 0, > 0 => 1 };", "<= 0;>= 0")]
    [Arguments("int M(int v) => v switch { < 0 => 0, not < 0 => 1 };", "<= 0")]
    [Arguments(
        "int M(int v, int w) => v switch { 0 => w switch { <= 0 => 1, > 0 => 2 }, _ => 0 };",
        ""
    )]
    [Arguments(
        "int M(int v) { switch (v) { case 5: return 2; case > 10: return 1; } return 0; }",
        "< 10;>= 10"
    )]
    [Arguments(
        "int M(int v) { switch (v) { case > 10: return 1; case 5: return 2; } return 0; }",
        ">= 10"
    )]
    [Arguments(
        "int M(int v) { switch (v) { case 10: return 1; case > 10: return 2; } return 0; }",
        "< 10"
    )]
    [Arguments("bool M(int v) => v is >= 0 and not 0;", "<= 0")]
    [Arguments("bool M(uint v) => v is >= 0 and < 9;", "<= 0;<= 9;> 0;>= 9")]
    public async Task Swaps_are_exactly_those_the_compiler_can_tell_apart(
        string member,
        string expected
    )
    {
        var swaps = Snippet
            .Collect($"class C {{ {member} }}")
            .Where(candidate => candidate.OperatorName == "RelationalPatternMutator")
            .ToArray();

        await Assert.That(swaps.SelectMany(Errors)).IsEmpty();
        await Assert
            .That(
                string.Join(
                    ';',
                    swaps.Select(swap => swap.ReplacementText).Order(StringComparer.Ordinal)
                )
            )
            .IsEqualTo(expected);
    }

    /// <summary>候補を一件だけ当てたソースの compile の Error</summary>
    /// <param name="candidate">当てる候補</param>
    /// <returns>置換と Error の記述</returns>
    private static IEnumerable<string> Errors(MutationCandidate candidate) =>
        Snippet
            .Parse(CandidatePatch.Source(candidate))
            .Model.Compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => $"{candidate.ReplacementText}: {diagnostic}");
}
