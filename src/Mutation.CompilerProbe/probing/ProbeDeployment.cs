using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Mutation.CompilerProbe;

/// <summary>テスト出力の file と、記録された csc の出力との対応</summary>
/// <remarks>
/// どの file がどの csc の出力かは、内容が一致することで決める。build が写す先の path と名前は使わない。
/// テスト出力に配備した assembly の csc から、参照とほかの入力を書いた csc を逆に辿った組が、テストの実行に届く csc である。
/// 同じ build でも、別の target framework の compile やほかのテストの project は届かない
/// </remarks>
internal sealed class ProbeDeployment
{
    /// <summary>csc ごとの、同じ内容の file の絶対 path</summary>
    private readonly Dictionary<ProbeCompile, List<string>> deployed = [];

    /// <summary>テストの実行に届く csc</summary>
    private readonly HashSet<ProbeCompile> reaching = [];

    /// <summary>記録された csc の出力の内容から、それを書いた csc への対応</summary>
    private readonly ILookup<string, ProbeCompile> byContent;

    /// <summary>記録された csc の出力の file 名から、それを書いた csc への対応</summary>
    private readonly ILookup<string, ProbeCompile> byName;

    /// <summary>csc の出力と同じ名前で、どの csc の出力とも内容が違う、配備された file。名前ごと</summary>
    private readonly Dictionary<string, string> foreign = new(StringComparer.Ordinal);

    /// <summary>参照 assembly の方を配備した csc と、その file</summary>
    private readonly Dictionary<ProbeCompile, string> references = [];

    /// <summary>読んだ file の内容</summary>
    private readonly FileDigests digests;
    /// <summary>csc の記録が無い配備された assembly の、参照する assembly の名前から file への対応。対象の参照用の形が変わるまで読まない</summary>
    private readonly Lazy<ILookup<string, string>> unrecorded;

    /// <summary>テスト出力の全 file の照合と、届く csc の列挙</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="compiles">記録された全ての csc</param>
    /// <param name="digests">読んだ file の内容</param>
    internal ProbeDeployment(string testOutput, IReadOnlyCollection<ProbeCompile> compiles, FileDigests digests)
    {
        this.digests = digests;
        ProbeCompile[] writing = [.. compiles.Where(compile => compile.Output is not null)];
        byContent = writing.SelectMany(compile => compile.Outputs.Distinct(StringComparer.Ordinal).Select(path => (compile, digest: digests.Of(path))))
            .Where(pair => pair.digest is not null).DistinctBy(pair => pair)
            .ToLookup(pair => pair.digest!, pair => pair.compile, StringComparer.Ordinal);
        byName = writing.ToLookup(compile => Path.GetFileName(compile.Output!), StringComparer.Ordinal);
        unrecorded = new Lazy<ILookup<string, string>>(() => Directory.EnumerateFiles(testOutput, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path) is ".dll" or ".exe" && !byContent.Contains(digests.Of(path)!))
            .SelectMany(path => References(path).Select(name => (name, path)))
            .ToLookup(pair => pair.name, pair => pair.path, StringComparer.OrdinalIgnoreCase));
        var lengths = writing.SelectMany(compile => compile.Outputs).Where(File.Exists).Select(path => new FileInfo(path).Length).ToHashSet();

        // 長さも名前も違う file は、どの csc の出力でもない
        foreach (var path in Directory.EnumerateFiles(testOutput, "*", SearchOption.AllDirectories)
            .Where(path => byName.Contains(Path.GetFileName(path)) || lengths.Contains(new FileInfo(path).Length)))
        {
            Place(path);
        }

        var pending = new Queue<ProbeCompile>(reaching);
        while (pending.TryDequeue(out var consumer))
        {
            foreach (var producer in consumer.Inputs.SelectMany(Producers).Where(reaching.Add))
            {
                pending.Enqueue(producer);
            }
        }
    }

    /// <summary>テストの実行に届く csc か</summary>
    /// <param name="compile">記録された csc</param>
    /// <returns>出力を配備したか、届く csc が出力を読めば真</returns>
    internal bool Reaches(ProbeCompile compile) => reaching.Contains(compile);

    /// <summary>csc の出力を配備した file</summary>
    /// <param name="compile">記録された csc</param>
    /// <param name="referenceChanged">参照用の形も変わったか</param>
    /// <returns>同じ内容の file の絶対 path。差し替える file の全ては決められなければ、理由</returns>
    internal (IReadOnlyList<string> Paths, string? Failure) Of(ProbeCompile compile, bool referenceChanged)
    {
        if (foreign.TryGetValue(Path.GetFileName(compile.Output!), out var unknown))
        {
            return ([], $"配備された '{unknown}' が、記録された csc の出力と一致しない");
        }

        if (referenceChanged && references.TryGetValue(compile, out var reference))
        {
            return ([], $"変わる参照 assembly を '{reference}' に配備している");
        }

        return referenceChanged && unrecorded.Value[Path.GetFileNameWithoutExtension(compile.Output!)].FirstOrDefault() is { } consumer
            ? ([], $"csc の記録が無い '{consumer}' が、参照用の形の変わる assembly を参照する")
            : (deployed.GetValueOrDefault(compile) ?? [], null);
    }

    /// <summary>assembly が参照する assembly の名前。managed の assembly でなければ空</summary>
    private static string[] References(string path)
    {
        using var image = new PEReader(File.OpenRead(path));
        try
        {
            if (!image.HasMetadata)
            {
                return [];
            }

            var metadata = image.GetMetadataReader();
            return [.. metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))];
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }

    /// <summary>配備された file 一つの、書いた csc への対応づけ</summary>
    private void Place(string path)
    {
        var digest = digests.Of(path)!;
        foreach (var producer in Producers(path))
        {
            reaching.Add(producer);
            if (digests.Of(producer.Output!) != digest)
            {
                references.TryAdd(producer, path);
                continue;
            }

            deployed.TryAdd(producer, []);
            deployed[producer].Add(path);
        }

        if (!byContent.Contains(digest))
        {
            foreign.TryAdd(Path.GetFileName(path), path);
        }
    }

    /// <summary>file を書いた csc。内容がどの csc の出力とも違えば、同じ file 名の出力を書いた全ての csc</summary>
    private IEnumerable<ProbeCompile> Producers(string path) =>
        digests.Of(path) is { } digest && byContent.Contains(digest) ? byContent[digest] : byName[Path.GetFileName(path)];
}
