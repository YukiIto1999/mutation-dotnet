using Mutation.Application;
using Mutation.Domain;
using System.Text.Json;

namespace Mutation.Infrastructure;

/// <summary>対象一件の入力の、捕捉したときの内容との照合</summary>
/// <remarks>
/// 判定一件ごとに照合するので、長さと更新日時が捕捉したときと同じ file は読まない。違うときだけ内容の hash を求め、同じ内容なら次から新しい更新日時と比べる。
/// 配備済みの file は、テスト assembly の deps.json が挙げるものに限る。テストが書く file と、deps.json に現れない設定や test data は見ない
/// </remarks>
internal sealed class InputWatch : IInputWatch
{
    /// <summary>deps.json の library の項目のうち、配備する file を挙げるもの</summary>
    private static readonly string[] AssetKinds = ["runtime", "native", "resources", "runtimeTargets"];

    /// <summary>テスト assembly と、その実行が読み込む配備済みの file</summary>
    private readonly WatchedFile[] deployed;

    /// <summary>build の入力</summary>
    private readonly WatchedFile[] built;

    /// <summary>照合する file の決まった見張りの構築</summary>
    private InputWatch(WatchedFile[] deployed, WatchedFile[] built)
    {
        this.deployed = deployed;
        this.built = built;
    }

    /// <summary>対象の入力の、今の内容の捕捉</summary>
    /// <param name="graph">対象とテストと、それらが参照する project の入力</param>
    /// <param name="testAssemblyPath">テスト assembly の絶対 path</param>
    /// <returns>今の内容を基準にした見張り</returns>
    public static InputWatch Capture(TargetGraph graph, string testAssemblyPath)
    {
        var deployed = Deployed(testAssemblyPath).ToHashSet(StringComparer.Ordinal);
        return new InputWatch(Observed(deployed), Observed(graph.Inputs.Where(path => !deployed.Contains(path))));
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Changed(InputScope scope) =>
        [.. (scope is InputScope.Deployed ? deployed : deployed.Concat(built)).Where(file => file.IsReplaced()).Select(file => file.Path)];

    /// <summary>file ごとの今の内容の捕捉</summary>
    private static WatchedFile[] Observed(IEnumerable<string> paths) => [.. paths.AsParallel().AsOrdered().Select(path => new WatchedFile(path))];

    /// <summary>テスト assembly、その deps.json と runtimeconfig.json、deps.json が挙げて実際に配備されている file</summary>
    private static IEnumerable<string> Deployed(string testAssemblyPath)
    {
        var deps = Path.ChangeExtension(testAssemblyPath, ".deps.json");
        string[] own = [testAssemblyPath, deps, Path.ChangeExtension(testAssemblyPath, ".runtimeconfig.json")];
        try
        {
            var names = AssetNames(deps);
            return own.Concat(Directory.EnumerateFiles(Path.GetDirectoryName(testAssemblyPath)!, "*", SearchOption.AllDirectories)
                .Where(path => names.Contains(Path.GetFileName(path))).ToArray());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return own;
        }
    }

    /// <summary>deps.json が挙げる、配備する file の名前。配備先では package の中の directory が落ちるので、名前だけで照らす</summary>
    private static HashSet<string> AssetNames(string depsPath)
    {
        using var stream = File.OpenRead(depsPath);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.TryGetProperty("targets", out var targets)
            ? targets.EnumerateObject()
                .SelectMany(target => target.Value.EnumerateObject())
                .SelectMany(library => AssetKinds.Select(kind => library.Value.TryGetProperty(kind, out var assets) ? assets : default))
                .Where(assets => assets.ValueKind is JsonValueKind.Object)
                .SelectMany(assets => assets.EnumerateObject())
                .Select(asset => Path.GetFileName(asset.Name))
                .ToHashSet(StringComparer.Ordinal)
            : [];
    }

    /// <summary>内容を捕捉した file 一件</summary>
    /// <param name="path">file の絶対 path</param>
    private sealed class WatchedFile(string path)
    {
        /// <summary>内容が捕捉したときと同じだと最後に確かめたときの、長さと更新日時</summary>
        /// <remarks>内容の hash より先に求める。後に求めると、二つの間に置き換わった file の更新日時を、前の内容のものと取り違える</remarks>
        private volatile Stamp known = Stamp.Of(path);

        /// <summary>捕捉したときの内容の hash。読めなかったときは不在</summary>
        private readonly string? content = InputClosure.HashOf(path);

        /// <summary>file の絶対 path</summary>
        public string Path { get; } = path;

        /// <summary>内容が捕捉したときと違うか</summary>
        public bool IsReplaced()
        {
            var now = Stamp.Of(Path);
            if (now == known)
            {
                return false;
            }

            if (InputClosure.HashOf(Path) != content)
            {
                return true;
            }

            known = now;
            return false;
        }
    }

    /// <summary>読まずに分かる file の状態</summary>
    /// <param name="Length">長さ。file が無ければ -1</param>
    /// <param name="ModifiedUtc">更新日時</param>
    private sealed record Stamp(long Length, DateTime ModifiedUtc)
    {
        /// <summary>file の今の状態</summary>
        /// <param name="path">file の絶対 path</param>
        /// <returns>長さと更新日時</returns>
        public static Stamp Of(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? new Stamp(file.Length, file.LastWriteTimeUtc) : new Stamp(-1, default);
        }
    }
}
