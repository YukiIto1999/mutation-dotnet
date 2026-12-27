using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Mutation.CompilerProbe;

/// <summary>テスト出力の file と、記録された csc の出力との対応</summary>
/// <remarks>
/// テスト出力に配備した assembly の csc から、参照とほかの入力を書いた csc を逆に辿った組が、テストの実行に届く csc である。
/// 同じ build でも、別の target framework の compile やほかのテストの project は届かない
/// </remarks>
internal sealed class ProbeDeployment
{
    /// <summary>csc ごとの、同じ内容の file の絶対 path</summary>
    private readonly Dictionary<ProbeCompile, List<string>> deployed = [];

    /// <summary>テストの実行に届く csc</summary>
    private readonly HashSet<ProbeCompile> reaching;

    /// <summary>csc の出力と同じ名前で、どの csc の出力とも内容が違う、配備された file。名前ごと</summary>
    private readonly Dictionary<string, string> foreign = new(StringComparer.Ordinal);

    /// <summary>参照 assembly の方を配備した csc と、その file</summary>
    private readonly Dictionary<ProbeCompile, string> references = [];

    /// <summary>csc の記録が無い配備された assembly の、参照する assembly の名前から file への対応。参照用の形が変わるまで読まない</summary>
    private readonly Lazy<ILookup<string, string>> unrecorded;

    /// <summary>テスト出力の全 file の照合と、届く csc の列挙</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="outputs">csc の出力の索引</param>
    internal ProbeDeployment(string testOutput, ProbeOutputs outputs)
    {
        unrecorded = new Lazy<ILookup<string, string>>(() =>
            Directory
                .EnumerateFiles(testOutput, "*", SearchOption.AllDirectories)
                .Where(path =>
                    Path.GetExtension(path) is ".dll" or ".exe" && !outputs.Matches(path)
                )
                .SelectMany(path => References(path).Select(name => (name, path)))
                .ToLookup(pair => pair.name, pair => pair.path, StringComparer.OrdinalIgnoreCase)
        );

        var placed = new HashSet<ProbeCompile>();
        foreach (var path in Directory.EnumerateFiles(testOutput, "*", SearchOption.AllDirectories))
        {
            foreach (var (producer, form) in outputs.Of(path))
            {
                placed.Add(producer);
                Place(producer, form, path);
            }
        }

        reaching = outputs.Closure(placed);
    }

    /// <summary>テストの実行に届く csc か</summary>
    /// <param name="compile">記録された csc</param>
    /// <returns>出力を配備したか、届く csc が出力を読めば真</returns>
    internal bool Reaches(ProbeCompile compile) => reaching.Contains(compile);

    /// <summary>csc の出力を配備した file</summary>
    /// <param name="compile">記録された csc</param>
    /// <param name="referenceChanged">参照用の形も変わったか</param>
    /// <returns>同じ内容の file の絶対 path。差し替える file の全ては決められなければ、理由</returns>
    internal (IReadOnlyList<string> Paths, string? Failure) Of(
        ProbeCompile compile,
        bool referenceChanged
    )
    {
        if (foreign.TryGetValue(Path.GetFileName(compile.Output!), out var unknown))
        {
            return ([], $"配備された '{unknown}' が、記録された csc の出力と一致しない");
        }

        if (referenceChanged && references.TryGetValue(compile, out var reference))
        {
            return ([], $"変わる参照 assembly を '{reference}' に配備している");
        }

        return
            referenceChanged
            && unrecorded.Value[Path.GetFileNameWithoutExtension(compile.Output!)].FirstOrDefault()
                is { } consumer
            ? ([], $"csc の記録が無い '{consumer}' が、参照用の形の変わる assembly を参照する")
            : (deployed.GetValueOrDefault(compile) ?? [], null);
    }

    /// <summary>配備された file 一つの、書いた csc への記録</summary>
    private void Place(ProbeCompile producer, OutputForm form, string path)
    {
        switch (form)
        {
            case OutputForm.Assembly:
                deployed.TryAdd(producer, []);
                deployed[producer].Add(path);
                break;
            case OutputForm.Reference:
                references.TryAdd(producer, path);
                break;
            default:
                foreign.TryAdd(Path.GetFileName(path), path);
                break;
        }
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
            return
            [
                .. metadata.AssemblyReferences.Select(handle =>
                    metadata.GetString(metadata.GetAssemblyReference(handle).Name)
                ),
            ];
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }
}
