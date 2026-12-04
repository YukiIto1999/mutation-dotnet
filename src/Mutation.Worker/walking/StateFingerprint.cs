using System.Reflection;

namespace Mutation.Worker;

/// <summary>根ごとの hash と、値が null だった根</summary>
/// <param name="Values">根の名前から hash への対応</param>
/// <param name="NullRoots">値が null だった根の名前</param>
internal sealed record StateSnapshot(IReadOnlyDictionary<string, ulong> Values, IReadOnlySet<string> NullRoots);

/// <summary>テストから到達し得る process 全体の状態の指紋</summary>
/// <remarks>
/// 根は、テスト assembly の directory から読み込んだ assembly と変異 assembly の全ての static field と、process の大域設定と、見張る書き込み先である
/// 未初期化の型の static field を読むと型の初期化子が走る。指紋を採る時点で第三者と対象の型を初期化することは、元の実行と同じとみなす
/// </remarks>
/// <param name="testAssembly">テスト assembly の絶対 path</param>
/// <param name="targetAssemblyName">変異 assembly の単純名</param>
internal sealed class StateFingerprint(string testAssembly, string targetAssemblyName)
{
    /// <summary>static field の根</summary>
    private readonly StateRoots roots = new(testAssembly, targetAssemblyName);

    /// <summary>根から辿る graph の hash</summary>
    private readonly GraphHash graph = new();

    /// <summary>見張る書き込み先</summary>
    private readonly IReadOnlyList<string> watched = ProcessState.Watched(testAssembly);

    /// <summary>根を持つ assembly の立場。大域設定と書き込み先は対象とみなす</summary>
    /// <param name="root">根の名前</param>
    /// <returns>根を持つ assembly の立場</returns>
    internal RootOwner OwnerOf(string root) => roots.OwnerOf(root);

    /// <summary>今の状態の指紋</summary>
    /// <returns>根ごとの hash</returns>
    internal StateSnapshot Take()
    {
        var values = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var nulls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.Current())
        {
            var value = Read(root.Field);
            if (value is null)
            {
                nulls.Add(root.Name);
            }

            values[root.Name] = graph.Of(value);
        }

        values["<process>"] = ProcessState.Knobs();
        foreach (var directory in watched)
        {
            values["<directory>" + directory] = ProcessState.Listing(directory);
        }

        return new StateSnapshot(values, nulls);
    }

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

/// <summary>証明付き共有実行の照合の基準</summary>
/// <remarks>
/// 不活性の実行では実行後の状態を次の基準にし、変異の実行では基準に戻ったかを確かめる
/// テスト assembly だけが使う第三者の library の状態は、テストの基盤の cache とみなして変化を基準に取り込む
/// 変異 assembly が使い得る第三者の library の根は、null から値を得た変化と新たに読み込まれた根だけを初期化とみなして取り込む
/// 変異 assembly とテスト assembly の根、大域設定、書き込み先の変化は取り込まない
/// </remarks>
/// <param name="create">最初の照合で指紋の採り方を作る関数</param>
internal sealed class WalkState(Func<StateFingerprint> create)
{
    /// <summary>指紋の採り方</summary>
    private StateFingerprint? fingerprint;

    /// <summary>照合の基準</summary>
    private StateSnapshot? reference;

    /// <summary>基準を採ってから process の状態が変わっていないか</summary>
    internal bool Fresh { get; private set; }

    /// <summary>今の状態を基準にする</summary>
    internal void Capture()
    {
        reference = Fingerprint().Take();
        Fresh = true;
    }

    /// <summary>不活性の実行の後で、基準からの変化を返して今の状態を次の基準にする</summary>
    /// <returns>初期化とみなせない変化の根の名前</returns>
    internal IReadOnlyList<string> Advance()
    {
        var after = Fingerprint().Take();
        var changes = Changes(reference!, after);
        reference = after;
        Fresh = true;
        return changes;
    }

    /// <summary>変異の実行の後で、基準に戻ったかの照合。戻らなければ基準は失効する</summary>
    /// <returns>初期化とみなせない変化の根の名前</returns>
    internal IReadOnlyList<string> Compare()
    {
        var after = Fingerprint().Take();
        var changes = Changes(reference!, after);
        Fresh = changes.Count == 0;
        if (Fresh)
        {
            reference = after;
        }

        return changes;
    }

    /// <summary>照合しない実行の後の基準の失効</summary>
    internal void Invalidate() => Fresh = false;

    /// <summary>指紋の採り方。最初の呼び出しで作る</summary>
    private StateFingerprint Fingerprint() => fingerprint ??= create();

    /// <summary>基準から変わった根のうち、取り込めないもの</summary>
    private List<string> Changes(StateSnapshot before, StateSnapshot after)
    {
        var owners = Fingerprint();
        var changes = after.Values
            .Where(pair => !before.Values.TryGetValue(pair.Key, out var old) || old != pair.Value)
            .Select(pair => pair.Key)
            .Where(root => owners.OwnerOf(root) switch
            {
                RootOwner.TestLibrary => false,
                RootOwner.ProgramLibrary => before.Values.ContainsKey(root) && !before.NullRoots.Contains(root),
                _ => true,
            })
            .ToList();
        changes.AddRange(before.Values.Keys.Where(name => !after.Values.ContainsKey(name)));
        return changes;
    }
}
