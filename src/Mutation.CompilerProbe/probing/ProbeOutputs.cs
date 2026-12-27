using System.Security.Cryptography;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc の出力の索引と、csc の入力から、その file を書いた csc への対応</summary>
/// <remarks>
/// どの file がどの csc の出力かは、内容が一致することで決める。build が写す先の path は使わない。
/// 内容がどの出力とも違うのに csc の出力と同じ名前を持つ file は、build が書き換えた出力かも知れないので、形の分からない出力として扱う
/// </remarks>
internal sealed class ProbeOutputs
{
    /// <summary>出力の長さ。長さがどの出力とも違う file は、内容を読まずにどの出力でもないと言える</summary>
    private readonly HashSet<long> lengths;

    /// <summary>出力の内容から、それを書いた csc と出力の形への対応</summary>
    private readonly ILookup<string, (ProbeCompile Producer, OutputForm Form)> byContent;

    /// <summary>出力の file 名から、それを書いた csc への対応</summary>
    private readonly ILookup<string, ProbeCompile> byName;

    /// <summary>csc ごとの、記録された csc の出力を読む入力</summary>
    private readonly Dictionary<ProbeCompile, ProbeLink[]> links = [];

    /// <summary>file ごとに一度だけ読む内容の digest。build を開いている間に file は変わらない</summary>
    private readonly Dictionary<string, string?> digests = new(StringComparer.Ordinal);

    /// <summary>出力の索引の構築</summary>
    /// <param name="compiles">記録された全ての csc</param>
    internal ProbeOutputs(IEnumerable<ProbeCompile> compiles)
    {
        ProbeCompile[] writing = [.. compiles.Where(compile => compile.Output is not null)];
        lengths = writing
            .SelectMany(compile => new[] { compile.Output, compile.Reference })
            .OfType<string>()
            .Where(File.Exists)
            .Select(path => new FileInfo(path).Length)
            .ToHashSet();
        byContent = writing
            .SelectMany(compile =>
                new[]
                {
                    (compile, path: compile.Output, form: OutputForm.Assembly),
                    (compile, path: compile.Reference, form: OutputForm.Reference),
                }
            )
            .Select(output =>
                (
                    output.compile,
                    output.form,
                    digest: output.path is null ? null : Digest(output.path)
                )
            )
            .Where(output => output.digest is not null)
            .ToLookup(
                output => output.digest!,
                output => (output.compile, output.form),
                StringComparer.Ordinal
            );
        byName = writing.ToLookup(
            compile => Path.GetFileName(compile.Output!),
            StringComparer.Ordinal
        );
    }

    /// <summary>file の内容が、記録された csc の出力と一致するか</summary>
    /// <param name="path">file の絶対 path</param>
    /// <returns>一致すれば真</returns>
    internal bool Matches(string path) => Digest(path) is { } digest && byContent.Contains(digest);

    /// <summary>file を書いた csc と出力の形</summary>
    /// <param name="path">file の絶対 path</param>
    /// <returns>内容が一致する全ての出力。無ければ、同じ file 名の出力を書いた全ての csc を、形が分からないものとして返す</returns>
    internal IEnumerable<(ProbeCompile Producer, OutputForm Form)> Of(string path) =>
        Digest(path) is { } digest && byContent.Contains(digest)
            ? byContent[digest]
            : byName[Path.GetFileName(path)].Select(producer => (producer, OutputForm.Unknown));

    /// <summary>csc の入力のうち、記録された csc の出力を読むもの</summary>
    /// <param name="consumer">入力を調べる csc</param>
    /// <returns>入力と、それを書いた csc の組</returns>
    internal IReadOnlyList<ProbeLink> Links(ProbeCompile consumer)
    {
        if (!links.TryGetValue(consumer, out var known))
        {
            known =
            [
                .. consumer.Inputs.SelectMany(input =>
                    Of(input.Path)
                        .Select(output => new ProbeLink(input, output.Producer, output.Form))
                ),
            ];
            links.Add(consumer, known);
        }

        return known;
    }

    /// <summary>指定した csc の出力から、入力を書いた csc を逆に辿って届く全ての csc</summary>
    /// <param name="consumers">辿り始める csc</param>
    /// <returns>辿り始めた csc を含む組</returns>
    internal HashSet<ProbeCompile> Closure(IEnumerable<ProbeCompile> consumers)
    {
        var closure = consumers.ToHashSet();
        var pending = new Queue<ProbeCompile>(closure);
        while (pending.TryDequeue(out var consumer))
        {
            foreach (
                var producer in Links(consumer).Select(link => link.Producer).Where(closure.Add)
            )
            {
                pending.Enqueue(producer);
            }
        }

        return closure;
    }

    /// <summary>file の内容の SHA-256 の 16 進。file が無いか、長さがどの出力とも違えば不在</summary>
    private string? Digest(string path)
    {
        if (!digests.TryGetValue(path, out var digest))
        {
            if (
                new FileInfo(path) is { Exists: true, Length: var length }
                && lengths.Contains(length)
            )
            {
                using var stream = File.OpenRead(path);
                digest = Convert.ToHexStringLower(SHA256.HashData(stream));
            }

            digests.Add(path, digest);
        }

        return digest;
    }
}

/// <summary>csc の出力の形</summary>
internal enum OutputForm
{
    /// <summary>実行時の assembly</summary>
    Assembly,

    /// <summary>参照 assembly</summary>
    Reference,

    /// <summary>csc の出力と同じ名前だが、どの出力とも内容が違う</summary>
    Unknown,
}

/// <summary>記録された csc の出力を読む、別の csc の入力一つ</summary>
/// <param name="Input">入力の file と役</param>
/// <param name="Producer">file を書いた csc</param>
/// <param name="Form">file の出力の形</param>
internal readonly record struct ProbeLink(ProbeInput Input, ProbeCompile Producer, OutputForm Form);
