using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>別の書き方の編集が作る本文の検査</summary>
public sealed class RephrasedTextFacts
{
    /// <summary>本体を先頭の脱出だけにする編集が await の無い本体を咎める警告も招かないこと</summary>
    /// <param name="signature">member の宣言</param>
    /// <param name="body">元の本体</param>
    /// <param name="expected">編集後の本体</param>
    [Test]
    [Arguments("void M()", "{ throw new Exception(); }", "{ /* removed */ }")]
    [Arguments("int M()", "{ return 1; }", "{ return default; }")]
    [Arguments(
        "async Task M()",
        "{ await Task.Yield(); }",
        "{ await global::System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false); }"
    )]
    [Arguments(
        "async Task<int> M()",
        "{ await Task.Yield(); return 1; }",
        "{ await global::System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(false); return default; }"
    )]
    public async Task A_nullified_body_keeps_only_its_exit(
        string signature,
        string body,
        string expected
    )
    {
        await Assert
            .That(Rephrased(signature, body, "MethodBodyNullifier", null))
            .IsEqualTo(expected);
    }

    /// <summary>条件を定数にする編集では実行する側の文を残し他には残る文が使う local 関数だけを残すこと</summary>
    /// <param name="value">条件に置く定数</param>
    /// <param name="body">元の本体(変える条件は x と 1 の比較)</param>
    /// <param name="expected">編集後の本体</param>
    [Test]
    [Arguments("true", "{ if (x > 1) { } Log(3); }", "{ /* removed */ Log(3); }")]
    [Arguments("true", "{ if (x > 1) { Log(1); Log(2); } Log(3); }", "{ Log(1); Log(2); Log(3); }")]
    [Arguments(
        "true",
        "{ if (x > 1) { var y = x; Log(y); } Log(3); }",
        "{ { var y = x; Log(y); } Log(3); }"
    )]
    [Arguments(
        "true",
        "{ if (x > 1) { int.TryParse(\"4\", out var y); } Log(3); }",
        "{ { int.TryParse(\"4\", out var y); } Log(3); }"
    )]
    [Arguments(
        "true",
        "{ if (x > 1) { Log(Twice(x)); return; } Log(1); int Twice(int n) { return n * 2; } Log(2); }",
        "{ Log(Twice(x)); return; int Twice(int n) { return n * 2; } }"
    )]
    [Arguments(
        "true",
        "{ Log(Twice(x)); if (x > 1) return; Log(1); int Twice(int n) { return n * 2; } }",
        "{ Log(Twice(x)); return; int Twice(int n) { return n * 2; } }"
    )]
    [Arguments(
        "true",
        "{ if (x > 1) return; Log(Twice(x)); int Twice(int n) { return n * 2; } }",
        "{ return; }"
    )]
    [Arguments(
        "false",
        "{ for (int i = 0, j = x; x > 1; i++) { Log(i + j); } Log(3); }",
        "{ /* removed */ Log(3); }"
    )]
    [Arguments(
        "false",
        "{\n#pragma warning disable CS0219\n if (x > 1) { Log(1); } Log(3); }",
        "{\n#pragma warning disable CS0219\n /* removed */ Log(3); }"
    )]
    public async Task A_constant_condition_keeps_only_the_taken_side(
        string value,
        string body,
        string expected
    )
    {
        await Assert
            .That(Rephrased("void M(int x)", body, "ConditionMutator", value))
            .IsEqualTo(expected);
    }

    /// <summary>見出しの変数の一つでも呼び出しで始まる for は呼び出しが消えるので取り除かないこと</summary>
    [Test]
    public async Task A_loop_that_calls_in_one_of_its_initializers_is_not_removed()
    {
        await Assert
            .That(
                Rephrased(
                    "void M(int x)",
                    "{ for (int i = 0, j = Math.Abs(x); x > 1; i++) { Log(i + j); } }",
                    "ConditionMutator",
                    "false"
                )
            )
            .IsNull();
    }

    /// <summary>取り除くと対応する #if だけが消える else 節は別の書き方で取り除かないこと</summary>
    [Test]
    public async Task An_else_clause_that_would_orphan_a_directive_is_not_removed()
    {
        await Assert
            .That(
                Rephrased(
                    "void M(int x)",
                    "{\nif (true) Log(1);\n#if !FEATURE\nelse if (x > 1) Log(2);\n#endif\nLog(3); }",
                    "ConditionMutator",
                    "false"
                )
            )
            .IsNull();
    }

    /// <summary>一つの変異の別の書き方を当てた後の member の本体</summary>
    /// <param name="signature">member の宣言</param>
    /// <param name="body">元の本体</param>
    /// <param name="name">演算子の名前</param>
    /// <param name="replacement">変異の置き換え(演算子の候補が一つなら不在)</param>
    /// <returns>編集後の本体(別の書き方が無ければ不在)</returns>
    private static string? Rephrased(
        string signature,
        string body,
        string name,
        string? replacement
    )
    {
        var prefix =
            $"using System; using System.Threading.Tasks; class C {{ static void Log(int n) => Console.Write(n); {signature} ";
        var source = $"{prefix}{body} }}";
        var candidate = Snippet
            .Collect(source)
            .Select(found => found.Origin ?? found)
            .Single(found =>
                found.OperatorName == name
                && (replacement is null || found.ReplacementText == replacement)
                && found.Target.SpanStart >= prefix.Length
                && found.Target.SpanStart < prefix.Length + body.Length
                && (name != "MethodBodyNullifier" || found.Target.SpanStart == prefix.Length)
            );
        return SourceEdits.Rephrase(candidate, out var edited) is null
            ? null
            : edited!.ToString()[prefix.Length..^2];
    }
}
