extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>状態の照合に使う、object graph の hash の検査</summary>
public sealed class GraphHashFacts
{
    /// <summary>対象とテストの object の中身と library の object の中身を、どちらがどちらを抱えていても別の hash に分けること</summary>
    [Test]
    public async Task Contents_belong_to_the_side_that_defined_the_object()
    {
        var inner = new ProgramNode();
        var library = new LibraryNode { Held = { inner } };
        var entries = new List<object> { library, new ProgramNode() };
        var program = new ProgramNode { Held = entries };
        var owners = new Dictionary<Type, StateOwner?>
        {
            [typeof(ProgramNode)] = StateOwner.Program,
            [typeof(LibraryNode)] = StateOwner.Library,
        };
        var hash = new GraphHash(type => owners.GetValueOrDefault(type));

        foreach (
            var (root, owner) in new[]
            {
                ((object)program, StateOwner.Program),
                (library, StateOwner.Library),
            }
        )
        {
            var before = Of(hash, root, owner);
            library.Held.Insert(0, new object());
            var cached = Of(hash, root, owner);
            library.Held.RemoveAt(0);
            inner.Value++;
            var written = Of(hash, root, owner);
            inner.Value--;

            await Assert.That(cached.Program).IsEqualTo(before.Program);
            await Assert.That(cached.Library).IsNotEqualTo(before.Library);
            await Assert.That(written.Program).IsNotEqualTo(before.Program);
            await Assert.That(written.Library).IsEqualTo(before.Library);
        }

        var complete = Of(hash, program);
        entries.Remove(library);

        await Assert.That(Of(hash, program).Program).IsNotEqualTo(complete.Program);
        await Assert
            .That(Of(hash, new LibraryNode(), StateOwner.Library).Program)
            .IsEqualTo(GraphHash.Nothing);
    }

    /// <summary>一つの根だけの採取</summary>
    /// <param name="hash">採る hash</param>
    /// <param name="root">根の値</param>
    /// <param name="owner">根を持つ側</param>
    /// <returns>その根の hash</returns>
    internal static RootHash Of(
        GraphHash hash,
        object root,
        StateOwner owner = StateOwner.Program
    ) => hash.Take([new GraphRoot(root, owner)])[0];

    /// <summary>対象とテストの object</summary>
    internal sealed class ProgramNode
    {
        /// <summary>数値の状態</summary>
        internal int Value;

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
