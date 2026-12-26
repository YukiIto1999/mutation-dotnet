using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>真偽値リテラルの変異の生成範囲の検査</summary>
public sealed class LiteralMutatorFacts
{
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
    [Arguments("own.ConfigureAwait(false)", true)]
    [Arguments("ConfigureAwait(false)", true)]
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
            """;

        var flips = Snippet.Collect(source)
            .Where(candidate => candidate.OperatorName == nameof(LiteralMutator) && candidate.ReplacementText is "true" or "false")
            .ToArray();

        await Assert.That(flips.Length).IsEqualTo(mutated ? 1 : 0);
    }
}
