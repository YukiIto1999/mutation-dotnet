using System.Reflection;

namespace Mutation.Worker;

/// <summary>基準からの状態の変化</summary>
/// <param name="Program">対象とテストの状態、大域設定、書き込み先のうち変わったものの名前</param>
/// <param name="Library">第三者の library の object の中身だけが変わった根の名前</param>
internal sealed record StateDelta(IReadOnlyList<string> Program, IReadOnlyList<string> Library)
{
    /// <summary>照合しなかった実行の変化</summary>
    internal static StateDelta None { get; } = new([], []);
}

/// <summary>テストから到達し得る process 全体の状態の指紋</summary>
/// <remarks>
/// 根は、テスト assembly の directory から読み込んだ assembly と変異 assembly の全ての static field と、process の大域設定と、見張る書き込み先である
/// 根を持つ型の初期化子を指紋を採る時点で走らせることは、元の実行と同じとみなす
/// </remarks>
/// <param name="testAssembly">テスト assembly の絶対 path</param>
/// <param name="targetAssemblyName">変異 assembly の単純名</param>
internal sealed class StateFingerprint(string testAssembly, string targetAssemblyName)
{
    /// <summary>static field の根</summary>
    private readonly StateRoots roots = new(testAssembly, targetAssemblyName);

    /// <summary>見張る書き込み先</summary>
    private readonly IReadOnlyList<string> watched = ProcessState.Watched(testAssembly);

    /// <summary>根から辿る graph の hash。最初の採取で作る</summary>
    private GraphHash? graph;

    /// <summary>今の状態の指紋。大域設定、見張る書き込み先、static field の順で、前に採った指紋と同じ位置は同じ根を指す</summary>
    /// <returns>根ごとの hash</returns>
    internal RootHash[] Take()
    {
        graph ??= new GraphHash(roots.OwnerOf);
        var current = roots.Current();
        var values = new RootHash[1 + watched.Count + current.Count];
        values[0] = new RootHash(ProcessState.Knobs(), 0);
        for (var i = 0; i < watched.Count; i++)
        {
            values[1 + i] = new RootHash(ProcessState.Listing(watched[i]), 0);
        }

        for (var i = 0; i < current.Count; i++)
        {
            values[1 + watched.Count + i] = graph.Of(Read(current[i].Field), current[i].Owner);
        }

        graph.Release();
        return values;
    }

    /// <summary>二つの指紋の違い</summary>
    /// <remarks>library の新しい根は、対象とテストの状態を抱えていなかったとみなして比べる。それ以外の新しい根は変化とみなす</remarks>
    /// <param name="before">先に採った指紋</param>
    /// <param name="after">後に採った指紋</param>
    /// <returns>変わった根の名前</returns>
    internal StateDelta Compare(RootHash[] before, RootHash[] after)
    {
        List<string> program = [];
        List<string> library = [];
        for (var i = 0; i < after.Length; i++)
        {
            var known = i < before.Length;
            var owned = !IsLibrary(i);
            if (known ? before[i].Program != after[i].Program : owned || after[i].Program != GraphHash.Nothing)
            {
                program.Add(Name(i));
            }
            else if (known ? before[i].Library != after[i].Library : !owned)
            {
                library.Add(Name(i));
            }
        }

        return new StateDelta(program, library);
    }

    /// <summary>指紋のこの位置が第三者の library の根か</summary>
    private bool IsLibrary(int index) => index > watched.Count && roots.Current()[index - 1 - watched.Count].Owner == StateOwner.Library;

    /// <summary>指紋のこの位置の根の名前</summary>
    private string Name(int index) => index switch
    {
        0 => "<process>",
        _ when index <= watched.Count => "<directory>" + watched[index - 1],
        _ => roots.Current()[index - 1 - watched.Count].Name,
    };

    /// <summary>static field の値。型の初期化が失敗した field は失敗の型で表す</summary>
    private static object? Read(FieldInfo field)
    {
        try
        {
            return field.GetValue(null);
        }
        catch (Exception failure) when (failure is TypeInitializationException or TargetInvocationException or FieldAccessException or NotSupportedException)
        {
            return failure.GetType();
        }
    }
}
