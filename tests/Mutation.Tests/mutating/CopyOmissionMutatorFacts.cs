using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Composition;
using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using Mutation.Infrastructure.Roslyn.Operators;
using TUnit.Core;
using static Mutation.Tests.CopyOmissionCandidates;

namespace Mutation.Tests;

/// <summary>構築時の転記漏れの候補と単体編集の検査</summary>
public sealed class CopyOmissionMutatorFacts
{
    /// <summary>コンストラクターの初期値と転記元の値が異なる射影</summary>
    private const string Projection = """
        public sealed class Reply(int count)
        {
            public int Count { get; init; } = count;
            public bool Ready { get; init; }
            static Reply Copy(Reply source) => new(41)
            {
                Count = source.Count,
                Ready = source.Ready
            };
            public static (bool, int) Observe()
            {
                var result = Copy(new Reply(7) { Ready = true });
                return (result.Ready, result.Count);
            }
        }
        """;

    /// <summary>転記元の値を確認するテストを失敗させる一件の正確なソース編集</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_omitting_the_observed_member_loses_its_value()
    {
        var (tree, model) = Snippet.Parse(Projection);
        var copies = Candidates(tree, model);
        await Assert.That(copies.Select(c => c.ReplacementText)).IsEquivalentTo(["", ""]);
        await Assert.That(Inspect(model.Compilation, Observe)).IsEqualTo((true, 7));
        var lines = (await tree.GetTextAsync()).Lines;
        foreach (var copy in copies)
        {
            var edit = ((SourceRendering.Rendered)SourceEdits.Render(copy)).Patch;
            var patched = Projection[..edit.Start] + edit.Text + Projection[edit.End..];
            var line = lines
                .GetLineFromPosition(copy.ReportTarget.SpanStart)
                .SpanIncludingLineBreak;
            await Assert.That(patched).IsEqualTo(Projection.Remove(line.Start, line.Length));
            var readinessOmitted = copy.ReportTarget.ToString() == "Ready = source.Ready";
            await Assert
                .That(Inspect(Snippet.Parse(patched).Model.Compilation, Observe))
                .IsEqualTo(readinessOmitted ? (false, 7) : (true, 41));
        }
    }

    /// <summary>戻り型が確定した生成式に対する省略候補の排他的な活性化</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Target_typed_method_returns_switch_one_copy_at_a_time()
    {
        var (tree, model) = Snippet.Parse(Projection);
        var root = await tree.GetRootAsync();
        var enabled = CandidateCollector.OperatorsFor([nameof(CopyOmissionMutator)]);
        var candidates = CandidateCollector.Collect(
            root,
            model,
            enabled,
            MutationPolicy.Everything
        );
        await Assert.That(candidates.Count).IsEqualTo(2);
        var rewritten = SchemataRewriter.Rewrite(
            root,
            candidates.Select((candidate, index) => (index, candidate)).ToArray(),
            new HashSet<int>()
        );
        var compilation = model
            .Compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options))
            .AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(MutantSwitchSource.Render(candidates.Count, "Reply"))
            );
        var values = Inspect(
            compilation,
            assembly =>
            {
                var activate = assembly
                    .GetType("MutationInjected.MutantSwitch")!
                    .GetMethod("Activate")!
                    .CreateDelegate<Action<int, long>>();
                var observe = assembly
                    .GetType("Reply")!
                    .GetMethod("Observe")!
                    .CreateDelegate<Func<(bool, int)>>();
                return Enumerable
                    .Range(-1, 3)
                    .Select(id =>
                    {
                        activate(id, long.MaxValue);
                        return observe();
                    })
                    .ToArray();
            }
        );
        await Assert.That(values.SequenceEqual([(true, 7), (true, 41), (false, 7)])).IsTrue();
    }

    /// <summary>明示した演算子だけを既定の登録順で選ぶ指定</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Omission_requires_an_explicit_registered_operator_name()
    {
        await Assert
            .That(CandidateCollector.OperatorsFor(null).Any(op => op is CopyOmissionMutator))
            .IsFalse();
        await Assert
            .That(
                CandidateCollector.OperatorsFor(["copyomissionmutator"]).Single()
                    is CopyOmissionMutator
            )
            .IsTrue();
        await Assert.That(BuildCore.OperatorSelectionError(["copyomissionmutator"])).IsNull();
    }

    /// <summary>単体編集後の生成物から観測する転記先の値</summary>
    /// <param name="assembly">元のソースか省略後のソースの生成物</param>
    /// <returns>コピー後の準備状態と件数</returns>
    private static (bool, int) Observe(Assembly assembly) =>
        assembly.GetType("Reply")!.GetMethod("Observe")!.CreateDelegate<Func<(bool, int)>>()();

    /// <summary>転記の結果を観測して解放する断片のコンパイル</summary>
    /// <typeparam name="T">読み込み文脈の外へ返す観測値の型</typeparam>
    /// <param name="compilation">実際に実行する検査対象のコンパイル</param>
    /// <param name="inspect">生成物に対する観測</param>
    /// <returns>転記の動作から得られた観測値</returns>
    /// <exception cref="InvalidOperationException">検査対象のコンパイル失敗</exception>
    private static T Inspect<T>(Compilation compilation, Func<Assembly, T> inspect)
    {
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        if (!emitted.Success)
        {
            throw new InvalidOperationException(string.Join('\n', emitted.Diagnostics));
        }

        stream.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            return inspect(context.LoadFromStream(stream));
        }
        finally
        {
            context.Unload();
        }
    }
}
