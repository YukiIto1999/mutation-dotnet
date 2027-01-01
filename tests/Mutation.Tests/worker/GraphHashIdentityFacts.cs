extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;
using static Mutation.Tests.GraphHashFacts;

namespace Mutation.Tests;

/// <summary>状態の照合に使う hash が同じ object を共有する場合と値の等しい別の object を使う場合を区別することの検査</summary>
public sealed class GraphHashIdentityFacts
{
    /// <summary>library の object を通してだけ辿れる対象とテストの object どうしの参照先の違いが対象とテストの hash に現れること</summary>
    [Test]
    public async Task Program_references_reached_through_a_library_keep_their_target()
    {
        var first = new ProgramNode();
        var second = new ProgramNode();
        var holder = new ProgramNode { Held = first };
        var library = new LibraryNode { Held = { first, second, holder } };
        var hash = new GraphHash(OwnerOf);

        var before = Of(hash, library, StateOwner.Library);
        holder.Held = second;

        await Assert
            .That(Of(hash, library, StateOwner.Library).Program)
            .IsNotEqualTo(before.Program);
    }

    /// <summary>library も抱える標準の collection の中身を対象とテストの object から辿れば対象とテストの状態として読むこと</summary>
    [Test]
    public async Task Collections_held_by_a_library_and_a_program_object_are_program_state()
    {
        var numbers = new List<int> { 1 };
        var library = new LibraryNode
        {
            Held =
            {
                numbers,
                new ProgramNode { Held = numbers },
            },
        };
        var hash = new GraphHash(OwnerOf);

        var before = Of(hash, library, StateOwner.Library);
        numbers[0] = 2;

        await Assert
            .That(Of(hash, library, StateOwner.Library).Program)
            .IsNotEqualTo(before.Program);
    }

    /// <summary>同じ文字列の共有と中身の等しい別の文字列を区別すること</summary>
    [Test]
    public async Task Shared_strings_differ_from_equal_copies()
    {
        var text = new string('a', 3);
        var texts = new[] { text, text };
        var hash = new GraphHash(OwnerOf);

        var shared = Of(hash, texts);
        texts.SetValue(new string('a', 3), 1);
        var copied = Of(hash, texts);
        texts[1] = text;

        await Assert.That(copied.Program).IsNotEqualTo(shared.Program);
        await Assert.That(Of(hash, texts).Program).IsEqualTo(shared.Program);
    }

    /// <summary>library の根が伸びてもそれと object を共有するだけの別の library の根では hash が変わらず共有をやめれば変わること</summary>
    [Test]
    public async Task Library_roots_sharing_an_object_do_not_follow_each_others_growth()
    {
        var shared = new LibraryNode();
        var growing = new List<object> { shared };
        GraphRoot[] roots =
        [
            new(growing, StateOwner.Library),
            new(new LibraryNode { Held = { shared } }, StateOwner.Library),
        ];
        var hash = new GraphHash(OwnerOf);

        var before = hash.Take(roots);
        growing.Insert(0, new LibraryNode());
        var grown = hash.Take(roots);
        roots[1] = new GraphRoot(
            new LibraryNode { Held = { new LibraryNode() } },
            StateOwner.Library
        );
        var copied = hash.Take(roots);

        await Assert.That(grown[0].Library).IsNotEqualTo(before[0].Library);
        await Assert.That(grown[1].Library).IsEqualTo(before[1].Library);
        await Assert.That(copied[1].Library).IsNotEqualTo(grown[1].Library);
    }

    /// <summary>二つの根が同じ object を抱えることと値の等しい別の object を抱えることを区別し一方の根が伸びても他方の根の hash は変わらないこと</summary>
    [Test]
    public async Task Roots_sharing_an_object_differ_from_roots_holding_equal_copies()
    {
        var shared = new ProgramNode();
        var growing = new List<object> { shared };
        GraphRoot[] roots =
        [
            new(growing, StateOwner.Program),
            new(shared, StateOwner.Program),
            new(new ProgramNode { Held = new ProgramNode() }, StateOwner.Program),
        ];
        var hash = new GraphHash(OwnerOf);

        var before = hash.Take(roots);
        roots.SetValue(new GraphRoot(new ProgramNode(), StateOwner.Program), 1);
        var copied = hash.Take(roots);
        roots[1] = new GraphRoot(shared, StateOwner.Program);
        growing.Add(new ProgramNode());
        var grown = hash.Take(roots);

        await Assert.That(copied[1].Program).IsNotEqualTo(before[1].Program);
        await Assert.That(grown[0].Program).IsNotEqualTo(before[0].Program);
        await Assert.That(grown[1].Program).IsEqualTo(before[1].Program);
        await Assert.That(grown[2].Program).IsEqualTo(before[2].Program);
    }

    /// <summary>この検査の型を定義した側</summary>
    private static StateOwner? OwnerOf(Type type) =>
        type switch
        {
            _ when type == typeof(ProgramNode) => StateOwner.Program,
            _ when type == typeof(LibraryNode) => StateOwner.Library,
            _ => null,
        };

    /// <summary>対象とテストの object</summary>
    private sealed class ProgramNode
    {
        /// <summary>抱える object</summary>
        internal object? Held;
    }

    /// <summary>library の object</summary>
    private sealed class LibraryNode
    {
        /// <summary>抱える object</summary>
        internal List<object> Held { get; } = new(4);
    }
}
