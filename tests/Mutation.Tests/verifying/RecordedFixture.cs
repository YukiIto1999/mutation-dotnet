namespace Mutation.Tests;

/// <summary>
/// 記録された build の一時の置き場
/// compile ごとに持つのは source と csc の引数と出力
/// </summary>
/// <remarks>
/// 記録された build は対象の Subject とそれを参照する Consumer と両方を参照する Tests の三つの compile
/// csc の引数を解釈した compilation から csc と同じ設定で書く出力
/// </remarks>
internal sealed partial class RecordedFixture : IDisposable
{
    /// <summary>対象の source</summary>
    internal const string Subject = """
        public static class Rates
        {
            public const int Limit = 10;

            public static int Price(int amount, int rate = 2) => amount * rate;
        }
        """;

    /// <summary>対象の既定値と定数を compile のときに自分の assembly へ写す利用側の source</summary>
    private const string Consumer = """
        public static class Shop
        {
            public static int Total(int amount) => Rates.Price(amount);

            public const byte Cap = Rates.Limit;
        }
        """;

    /// <summary>対象を参照するが対象の定数も既定値も写さないテストの source</summary>
    private const string Tests =
        "public static class ShopTests { public static bool Sells() => Shop.Total(1) == Rates.Price(1, 2); }";

    /// <summary>全 compile の source と出力の root</summary>
    private readonly string root = Directory
        .CreateTempSubdirectory("mutation-probe-cascade-")
        .FullName;

    /// <summary>csc を起動する順の compile の名前と csc の引数</summary>
    private readonly List<(string Name, List<string> Arguments)> compiles = [];

    /// <summary>三つの compile と足した compile の build とテスト出力への配備</summary>
    /// <param name="undeployed">Subject を参照しテスト出力に配備しない compile の名前と source</param>
    public RecordedFixture(params (string Name, string Source)[] undeployed)
    {
        Add("Subject", Subject);
        Add("Consumer", Consumer, "Subject");
        foreach (var (name, source) in undeployed)
        {
            Add(name, source, "Subject");
        }

        Add("Tests", Tests, "Subject", "Consumer");
        Build(undeployed.Select(compile => compile.Name).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Consumer の出力を検査器で作り直せないことにする理由</summary>
    public string? DependentObstacle { get; set; }

    /// <summary>対象を参照するのに csc の記録が無い project の file 名(無ければ不在)</summary>
    public string? Unrecorded { get; set; }

    /// <summary>対象の compile の名前</summary>
    public string Target { get; init; } = "Subject";

    /// <summary>テストの project が必要とする project の compile の名前</summary>
    public IReadOnlyList<string> Required { get; init; } = ["Subject", "Consumer", "Tests"];

    /// <summary>Subject の source の path</summary>
    public string SubjectSource => Path.Combine(root, "Subject", "Subject.cs");

    /// <summary>テスト出力の directory</summary>
    private string TestOutput => Path.Combine(root, "bin");

    /// <summary>テスト出力に配備した assembly の path</summary>
    public string Deployed(string name) => Path.Combine(TestOutput, name + ".dll");

    /// <summary>複数の compile の source に同じ文書を追加する処理と build のやり直し</summary>
    public void Share(string source, params string[] owners)
    {
        var path = Path.Combine(root, "Shared.cs");
        File.WriteAllText(path, source);
        foreach (var (_, arguments) in compiles.Where(compile => owners.Contains(compile.Name)))
        {
            arguments.Add(path);
        }

        Build([]);
    }

    /// <summary>compile の手書きの source の置き換えと build のやり直し</summary>
    /// <param name="name">compile の名前</param>
    /// <param name="source">新しい source</param>
    public void Write(string name, string source)
    {
        File.WriteAllText(Path.Combine(root, name, name + ".cs"), source);
        Build([]);
    }

    /// <summary>compile への csc の引数の追加と build のやり直し</summary>
    /// <param name="name">compile の名前</param>
    /// <param name="argument">足す引数</param>
    public void Extend(string name, string argument)
    {
        Arguments(name).Add(argument);
        Build([]);
    }

    /// <summary>compile が持つ Subject への参照を参照 assembly から実行時の assembly に付け替えて行う build のやり直し</summary>
    /// <param name="name">compile の名前</param>
    public void LinkImplementation(string name)
    {
        var arguments = Arguments(name);
        arguments[arguments.IndexOf($"/reference:{Reference("Subject")}")] =
            $"/reference:{Output("Subject")}";
        Build([]);
    }

    /// <summary>対象を参照するのに csc の記録が無い assembly をテスト出力に配備する処理</summary>
    public void DeployUnrecorded(string name)
    {
        Add(
            name,
            $"public static class {name} {{ public static int Price() => Rates.Price(1, 1); }}",
            "Subject"
        );
        RecordedCscOutput.Compile(Path.Combine(root, name), compiles[^1].Arguments);
        compiles.RemoveAt(compiles.Count - 1);
        File.Copy(Output(name), Deployed(name));
    }

    /// <summary>source を編集した全ての compile のやり直し(テスト出力は変更なし)</summary>
    /// <param name="find">置き換える text</param>
    /// <param name="replacement">挿入する text</param>
    /// <param name="document">編集する文書を示す root からの相対 path(省略時は対象の source)</param>
    /// <returns>compile の名前・書いた assembly の内容</returns>
    public IReadOnlyList<(string Name, byte[] Assembly)> Rebuild(
        string find,
        string replacement,
        string? document = null
    )
    {
        var path = document is null ? SubjectSource : Path.Combine(root, document);
        File.WriteAllText(
            path,
            File.ReadAllText(path).Replace(find, replacement, StringComparison.Ordinal)
        );
        foreach (var (name, arguments) in compiles)
        {
            RecordedCscOutput.Compile(Path.Combine(root, name), arguments);
        }

        return
        [
            .. compiles.Select(compile => (compile.Name, File.ReadAllBytes(Output(compile.Name)))),
        ];
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>source の書き出しと csc の引数の組み立て</summary>
    private void Add(string name, string source, params string[] references)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        Directory.CreateDirectory(Path.Combine(directory, "obj", "ref"));
        File.WriteAllText(Path.Combine(directory, name + ".cs"), source);
        compiles.Add(
            (
                name,
                [
                    "/target:library",
                    "/deterministic+",
                    "/nostdlib+",
                    $"/out:{Output(name)}",
                    $"/refout:{Reference(name)}",
                    .. Platform()
                        .Concat(references.Select(Reference))
                        .Select(path => $"/reference:{path}"),
                    name + ".cs",
                ]
            )
        );
    }

    /// <summary>全ての compile を実行し指定しない compile の出力をテスト出力に配備する処理</summary>
    private void Build(HashSet<string> undeployed)
    {
        Directory.CreateDirectory(TestOutput);
        foreach (var (name, arguments) in compiles)
        {
            RecordedCscOutput.Compile(Path.Combine(root, name), arguments);
            if (!undeployed.Contains(name))
            {
                File.Copy(Output(name), Deployed(name), overwrite: true);
            }
        }
    }

    /// <summary>compile の csc の引数</summary>
    private List<string> Arguments(string name) =>
        compiles.Single(compile => compile.Name == name).Arguments;

    /// <summary>compile の project の path</summary>
    private string ProjectFile(string name) => Path.Combine(root, name, name + ".csproj");

    /// <summary>csc が書く assembly の path</summary>
    public string Output(string name) => Path.Combine(root, name, "obj", name + ".dll");

    /// <summary>csc が書く参照 assembly の path</summary>
    private string Reference(string name) => Path.Combine(root, name, "obj", "ref", name + ".dll");

    /// <summary>object を持ちこの process が読み込める assembly</summary>
    private static IEnumerable<string> Platform() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path =>
                Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll"
            );
}
