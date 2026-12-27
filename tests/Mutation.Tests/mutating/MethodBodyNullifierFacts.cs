using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>member 本体の早期脱出変異の形の検査</summary>
public sealed class MethodBodyNullifierFacts
{
    /// <summary>void method に対する素の return の生成</summary>
    [Test]
    public async Task Void_bodies_get_a_bare_return_guard()
    {
        var guard = SoleGuard("class C { int n; void M() { n = 1; } }");
        await Assert.That(guard).IsEqualTo("return;");
    }

    /// <summary>値を返す method に対する return default の生成</summary>
    [Test]
    public async Task Value_returning_bodies_get_a_default_return_guard()
    {
        var guard = SoleGuard("class C { int M() { return 1 + 2; } }");
        await Assert.That(guard).IsEqualTo("return default;");
    }

    /// <summary>null を返せないと宣言した文字列と collection に対する、空の値を返す return の生成</summary>
    /// <param name="signature">本体を持つ member の宣言</param>
    /// <param name="expected">先頭に挿す return</param>
    /// <returns>候補の形の非同期検査</returns>
    [Test]
    [Arguments("string M()", "return \"\";")]
    [Arguments("string? M()", "return default;")]
    [Arguments("int[] M()", "return [];")]
    [Arguments("System.Collections.Generic.IReadOnlyList<int> M()", "return [];")]
    [Arguments("System.Collections.Generic.List<int>? M()", "return default;")]
    [Arguments("async System.Threading.Tasks.Task<string> M()", "return \"\";")]
    [Arguments("System.Threading.Tasks.Task<string> M()", "return default;")]
    [Arguments("System.Version M()", "return default;")]
    public async Task Members_that_must_not_return_null_return_an_empty_value(
        string signature,
        string expected
    )
    {
        var guard = SoleGuard(
            $"#nullable enable\nclass C {{ {signature} {{ System.Console.Write(1); throw new System.Exception(); }} }}"
        );
        await Assert.That(guard).IsEqualTo(expected);
    }

    /// <summary>挿す return と同じ値を返すだけの本体では、振る舞いの変わらない変異を作らないこと</summary>
    /// <param name="member">本体を持つ member</param>
    /// <param name="expected">候補の数</param>
    /// <returns>候補の数の非同期検査</returns>
    [Test]
    [Arguments("int M() { return 0; }", 0)]
    [Arguments("int M() { return 1; }", 1)]
    [Arguments("int? M() { return 0; }", 1)]
    [Arguments("object M() { return 0; }", 1)]
    [Arguments("bool M() { return false; }", 0)]
    [Arguments("string? M() { return null; }", 0)]
    [Arguments("System.TimeSpan M() { return default; }", 0)]
    [Arguments("string M() { return string.Empty; }", 0)]
    [Arguments("string M() { return \"\"; }", 0)]
    [Arguments("string M() { return \"a\"; }", 1)]
    [Arguments("int[] M() { return []; }", 0)]
    [Arguments("int[] M() { return System.Array.Empty<int>(); }", 0)]
    [Arguments("int[] M() { return [1]; }", 1)]
    public async Task Bodies_that_already_return_the_empty_value_are_not_nullified(
        string member,
        int expected
    )
    {
        var candidates = Snippet.Collect($"#nullable enable\nclass C {{ {member} }}");
        await Assert
            .That(candidates.Count(c => c.OperatorName == "MethodBodyNullifier"))
            .IsEqualTo(expected);
    }

    /// <summary>iterator に対する yield break の生成</summary>
    [Test]
    public async Task Iterator_bodies_get_a_yield_break_guard()
    {
        var source =
            "class C { System.Collections.Generic.IEnumerable<int> M() { yield return 1; } }";
        var guard = SoleGuard(source);
        await Assert.That(guard).IsEqualTo("yield break;");
    }

    /// <summary>async Task に対する素の return の生成</summary>
    [Test]
    public async Task Async_task_bodies_get_a_bare_return_guard()
    {
        var source =
            "class C { async System.Threading.Tasks.Task M() { await System.Threading.Tasks.Task.Yield(); } }";
        var guard = SoleGuard(source);
        await Assert.That(guard).IsEqualTo("return;");
    }

    /// <summary>out 引数を持つ method に対する生成の抑止</summary>
    [Test]
    public async Task Bodies_with_out_parameters_are_not_nullified()
    {
        var candidates = Snippet.Collect("class C { void M(out int value) { value = 1; } }");
        await Assert
            .That(candidates.Count(c => c.OperatorName == "MethodBodyNullifier"))
            .IsEqualTo(0);
    }

    /// <summary>式本体 member に対する生成の抑止</summary>
    [Test]
    public async Task Expression_bodied_members_are_not_nullified()
    {
        var candidates = Snippet.Collect("class C { int M() => 1; }");
        await Assert
            .That(candidates.Count(c => c.OperatorName == "MethodBodyNullifier"))
            .IsEqualTo(0);
    }

    private static string SoleGuard(string source)
    {
        var guards = Snippet
            .Collect(source)
            .Where(c => c.OperatorName == "MethodBodyNullifier")
            .Select(c => c.ReplacementText)
            .ToArray();
        return guards is [var only] ? only : $"候補が {guards.Length} 件";
    }
}
