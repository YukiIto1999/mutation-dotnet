using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>真偽値リテラルの変異の生成範囲の検査</summary>
public sealed class LiteralMutatorFacts
{
    /// <summary>補間結果を文字列として使うときだけ空文字列に変え、書式と引数を保持する場合は変えないこと</summary>
    [Test]
    public async Task Only_interpolations_converted_to_string_become_empty_strings()
    {
        const string source = """
            class C {
                System.FormattableString Format(int n) => $"value={n}";
                string Text(int n) => $"text={n}";
            }
            """;
        var candidate = Snippet
            .Collect(source)
            .Single(c => c.OperatorName == nameof(LiteralMutator));
        await Assert
            .That(CandidatePatch.Source(candidate))
            .IsEqualTo(source.Replace("$\"text={n}\"", "\"\"", StringComparison.Ordinal));
    }

    /// <summary>定数のループ条件は反転せず、本体の引数だけを反転すること</summary>
    [Test]
    public async Task Literal_loop_conditions_are_not_flipped()
    {
        const string source =
            "class C { void M(bool b) { do M(true); while (false); for (; false;) M(true); while (false) M(true); } }";
        var flips = Snippet.Collect(source).Where(c => c.OperatorName == nameof(LiteralMutator));
        await Assert
            .That(flips.Select(c => c.ReplacementText))
            .IsEquivalentTo(["false", "false", "false"]);
    }

    /// <summary>task の続きを元の文脈へ戻す指定を変異させず、同じ名前の別の method の引数を変異させること</summary>
    /// <param name="call">真偽値リテラルを渡す呼び出し</param>
    /// <param name="mutated">真偽値リテラルが変異するか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("task.ConfigureAwait(false)", false)]
    [Arguments("task.ConfigureAwait(continueOnCapturedContext: true)", false)]
    [Arguments("task?.ConfigureAwait(false)", false)]
    [Arguments("value.ConfigureAwait(false)", false)]
    [Arguments("disposable.ConfigureAwait(false)", false)]
    [Arguments("task.ConfigureAwait((false))", false)]
    [Arguments("TaskAsyncEnumerableExtensions.ConfigureAwait(disposable, false)", false)]
    [Arguments(
        "TaskAsyncEnumerableExtensions.ConfigureAwait(continueOnCapturedContext: false, source: disposable)",
        false
    )]
    [Arguments("own.ConfigureAwait(false)", true)]
    [Arguments("ConfigureAwait(false)", true)]
    [Arguments("own.ConfigureAwait(repeat: false)", true)]
    [Arguments("own.Other(false)", true)]
    public async Task Continuation_context_flags_of_tasks_are_not_mutated(string call, bool mutated)
    {
        var source = $$"""
            using System;
            using System.Threading.Tasks;
            class Own
            {
                public object ConfigureAwait(bool value) => this;
                public object Other(bool value) => this;
                public object? M(Task task, ValueTask<int> value, IAsyncDisposable disposable, Own own) => {{call}};
            }
            namespace System.Threading.Tasks
            {
                static class Retries { public static object ConfigureAwait(this Own own, bool repeat) => own; }
            }
            """;

        var flips = Snippet
            .Collect(source)
            .Where(candidate =>
                candidate.OperatorName == nameof(LiteralMutator)
                && candidate.ReplacementText is "true" or "false"
            )
            .ToArray();

        await Assert.That(flips.Length).IsEqualTo(mutated ? 1 : 0);
    }
}
