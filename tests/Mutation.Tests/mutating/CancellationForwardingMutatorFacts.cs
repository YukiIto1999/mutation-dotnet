using System.Reflection;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>引数から下流に渡す取消通知だけを失わせる単体編集の検査</summary>
public sealed class CancellationForwardingMutatorFacts
{
    /// <summary>同名の独自型、参照引数、評価に副作用のある getter を残し、名前付き引数の転送だけを止める検査</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Patch_drops_the_forwarded_signal_without_changing_overload_or_other_arguments()
    {
        const string code = """
            using Token = System.Threading.CancellationToken;
            public struct CancellationToken { }
            public static class Flow
            {
                static int Observe(Token token) => token.IsCancellationRequested ? 3 : 5;
                static int Observe(object boxed) => 17;
                static int Fake(CancellationToken ct) => Other(ct);
                static int Other(CancellationToken ct) => 0;
                static Token Read(ref Token ct) => ct;
                static Token FromProperty => new Token(true);
                static int Forward(Token ct) => Observe(token: ct) + Observe(FromProperty) + Observe(Read(ref ct));
                public static int Call() => Forward(new Token(true));
            }
            """;
        var (tree, model) = Snippet.Parse(code);
        var candidates = CandidateCollector.Collect(
            await tree.GetRootAsync(),
            model,
            CandidateCollector.OperatorsFor([nameof(CancellationForwardingMutator)]),
            MutationPolicy.Everything
        );
        var edit = ((SourceRendering.Rendered)SourceEdits.Render(candidates.Single())).Patch;
        var patched = code[..edit.Start] + edit.Text + code[edit.End..];
        await Assert
            .That(patched)
            .IsEqualTo(
                code.Replace(
                    "token: ct",
                    "token: global::System.Threading.CancellationToken.None",
                    StringComparison.Ordinal
                )
            );
        static int Call(Assembly assembly) =>
            assembly.GetType("Flow")!.GetMethod("Call")!.CreateDelegate<Func<int>>()();
        await Assert.That(Snippet.Inspect(model.Compilation, Call)).IsEqualTo(9);
        await Assert
            .That(Snippet.Inspect(Snippet.Parse(patched).Model.Compilation, Call))
            .IsEqualTo(11);
    }
}
