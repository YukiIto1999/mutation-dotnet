using System.Text.Json;
using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure;

/// <summary>対象一件の入力と捕捉したときの内容との照合</summary>
/// <remarks>
/// 判定一件ごとに照合するので状態 (<see cref="FileStamp"/>) が捕捉したときと同じ file は読み取りの対象外
/// 状態が違うときだけ内容の hash を求めて同じ内容なら次から新しい状態と比較
/// 配備済みの file のうち対象はテスト assembly の deps.json が挙げるものだけ
/// テストが書く file と deps.json に現れない設定や test data は照合の対象外
/// </remarks>
internal sealed class InputWatch : IInputWatch
{
    /// <summary>deps.json の library の項目のうち配備する file を挙げるもの</summary>
    private static readonly string[] AssetKinds =
    [
        "runtime",
        "native",
        "resources",
        "runtimeTargets",
    ];

    /// <summary>テスト assembly とその実行が読み込む配備済みの file</summary>
    private readonly WatchedFile[] deployed;

    /// <summary>build の入力</summary>
    private readonly WatchedFile[] built;

    /// <summary>照合する file の決まった見張りの構築</summary>
    private InputWatch(WatchedFile[] deployed, WatchedFile[] built)
    {
        this.deployed = deployed;
        this.built = built;
    }

    /// <summary>対象となる入力の今の内容の捕捉</summary>
    /// <param name="graph">対象とテストとそれらが参照する project の入力</param>
    /// <param name="testAssemblyPath">テスト assembly の絶対 path</param>
    /// <returns>今の内容を基準にした見張り</returns>
    public static InputWatch Capture(TargetGraph graph, string testAssemblyPath)
    {
        var deployed = Deployed(testAssemblyPath).ToHashSet(StringComparer.Ordinal);
        return new InputWatch(
            Observed(deployed),
            Observed(graph.Inputs.Where(path => !deployed.Contains(path)))
        );
    }

    /// <summary>捕捉した内容に基づく file の内容の hash の求め方</summary>
    /// <returns>
    /// file の絶対 path から内容の hash への対応
    /// 見張っていない file は今の内容を読み取り
    /// </returns>
    public Func<string, Result<string, UnverifiedInput>> Hashes()
    {
        var captured = deployed
            .Concat(built)
            .ToDictionary(file => file.Path, file => file.Content, StringComparer.Ordinal);
        return path =>
            captured.TryGetValue(path, out var content) ? content : InputClosure.HashOf(path);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Changed(InputScope scope) =>
        [
            .. (scope is InputScope.Deployed ? deployed : deployed.Concat(built))
                .Where(file => file.IsReplaced())
                .Select(file => file.Path),
        ];

    /// <summary>file ごとの今の内容の捕捉</summary>
    private static WatchedFile[] Observed(IEnumerable<string> paths) =>
        [.. paths.AsParallel().AsOrdered().Select(path => new WatchedFile(path))];

    /// <summary>
    /// テスト assembly とその deps.json・runtimeconfig.json
    /// deps.json が挙げて実際に配備されている file
    /// </summary>
    private static IEnumerable<string> Deployed(string testAssemblyPath)
    {
        var deps = Path.ChangeExtension(testAssemblyPath, ".deps.json");
        string[] own =
        [
            testAssemblyPath,
            deps,
            Path.ChangeExtension(testAssemblyPath, ".runtimeconfig.json"),
        ];
        try
        {
            var names = AssetNames(deps);
            return own.Concat(
                Directory
                    .EnumerateFiles(
                        Path.GetDirectoryName(testAssemblyPath)!,
                        "*",
                        SearchOption.AllDirectories
                    )
                    .Where(path => names.Contains(Path.GetFileName(path)))
                    .ToArray()
            );
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return own;
        }
    }

    /// <summary>
    /// deps.json が挙げる配備対象の file の名前
    /// 配備先では package の中の directory が落ちるので名前だけでの照合
    /// </summary>
    private static HashSet<string> AssetNames(string depsPath)
    {
        using var stream = File.OpenRead(depsPath);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.TryGetProperty("targets", out var targets)
            ? targets
                .EnumerateObject()
                .SelectMany(target => target.Value.EnumerateObject())
                .SelectMany(library =>
                    AssetKinds.Select(kind =>
                        library.Value.TryGetProperty(kind, out var assets) ? assets : default
                    )
                )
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
        /// <summary>内容が捕捉したときと同じだと最後に確かめたときの状態</summary>
        /// <remarks>
        /// 状態の取得は内容の hash より先
        /// 状態を後に求めると二つの間に置き換わった file の状態を前の内容のものと誤認
        /// </remarks>
        private volatile FileStamp known = FileStamps.Of(path);

        /// <summary>
        /// 捕捉したときの内容の hash
        /// 確かめられなかった場合はその理由
        /// </summary>
        public Result<string, UnverifiedInput> Content { get; } = InputClosure.HashOf(path);

        /// <summary>file の絶対 path</summary>
        public string Path { get; } = path;

        /// <summary>内容が捕捉したときと違うか</summary>
        public bool IsReplaced()
        {
            var now = FileStamps.Of(Path);
            if (now == known)
            {
                return false;
            }

            if (InputClosure.HashOf(Path) != Content)
            {
                return true;
            }

            known = now;
            return false;
        }
    }
}
