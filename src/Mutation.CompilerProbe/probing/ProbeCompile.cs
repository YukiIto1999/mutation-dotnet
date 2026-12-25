using System.Security.Cryptography;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Roslyn;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc の起動一つの、解釈した引数と入出力の file</summary>
internal sealed class ProbeCompile
{
    /// <summary>参照する assembly の絶対 path</summary>
    private readonly HashSet<string> references;

    /// <summary>参照する assembly のほかの入力の絶対 path。source、analyzer、resource など</summary>
    private readonly string[] others;

    /// <summary>引数の解釈</summary>
    /// <param name="directory">csc を起動した作業 directory</param>
    /// <param name="arguments">記録された csc の引数</param>
    internal ProbeCompile(string directory, IReadOnlyList<string> arguments)
    {
        Parsed = CSharpCommandLineParser.Default.Parse(arguments, directory, sdkDirectory: null);
        Directory = Parsed.BaseDirectory ?? directory;
        references = Parsed.MetadataReferences.Select(reference => Path.GetFullPath(reference.Reference, Directory)).ToHashSet(StringComparer.Ordinal);
        Sources = Parsed.SourceFiles.Select(file => Path.GetFullPath(file.Path, Directory)).ToHashSet(StringComparer.Ordinal);
        others = [.. CompilerInputs.Read(Parsed, arguments, Directory).Where(path => !references.Contains(path) && !Sources.Contains(path))];
    }

    /// <summary>解釈した引数</summary>
    internal CSharpCommandLineArguments Parsed { get; }

    /// <summary>相対 path の基準にする directory</summary>
    internal string Directory { get; }

    /// <summary>手書きの source の絶対 path</summary>
    internal IReadOnlySet<string> Sources { get; }

    /// <summary>csc が書いた assembly の絶対 path。引数が出力の名前を持たなければ不在</summary>
    internal string? Output => Parsed.OutputFileName is { } name ? Path.Combine(Parsed.OutputDirectory, name) : null;

    /// <summary>csc が書いた assembly と参照 assembly の絶対 path</summary>
    internal IEnumerable<string> Outputs => new[] { Output, Parsed.OutputRefFilePath }.OfType<string>();

    /// <summary>手書きの source のほかの全ての入力の絶対 path</summary>
    internal IEnumerable<string> Inputs => references.Concat(others);

    /// <summary>参照する assembly のうち、file 名が一致するか内容が一致するもの</summary>
    /// <param name="output">csc が書いた assembly の絶対 path</param>
    /// <param name="digests">読んだ file の内容</param>
    /// <param name="contents">探す内容の digest</param>
    /// <returns>参照の絶対 path と、内容の digest。読めなければ digest は不在</returns>
    internal IEnumerable<(string Path, string? Digest)> References(string output, FileDigests digests, IReadOnlySet<string> contents) =>
        references.Select(path => (path, digests.Of(path)))
            .Where(pair => (pair.Item2 is { } digest && contents.Contains(digest)) || Path.GetFileName(pair.path) == Path.GetFileName(output));

    /// <summary>参照する assembly のほかの入力のうち、指定した内容を持つもの</summary>
    /// <param name="digests">読んだ file の内容</param>
    /// <param name="contents">探す内容の digest</param>
    /// <returns>入力の絶対 path。無ければ不在</returns>
    internal string? Consumes(FileDigests digests, IReadOnlySet<string> contents) =>
        Array.Find(others, path => digests.Of(path) is { } digest && contents.Contains(digest));
}

/// <summary>build の間に変わらない file の内容の digest。file ごとに一度だけ読む</summary>
internal sealed class FileDigests
{
    private readonly Dictionary<string, string?> known = new(StringComparer.Ordinal);

    /// <summary>file の内容の SHA-256</summary>
    /// <param name="path">file の絶対 path</param>
    /// <returns>digest の 16 進。file が無ければ不在</returns>
    internal string? Of(string path)
    {
        if (!known.TryGetValue(path, out var digest))
        {
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                digest = Convert.ToHexStringLower(SHA256.HashData(stream));
            }

            known.Add(path, digest);
        }

        return digest;
    }
}
