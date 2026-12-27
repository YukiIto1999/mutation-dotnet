using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Mutation.CompilerProbe;

/// <summary>csc と同じく引数から決める、出力に添える Win32 資源と pdb に埋め込む text</summary>
internal static class CscEmitInputs
{
    /// <summary>csc と同じ Win32 資源。資源の file が無ければ版の情報と manifest と icon から作る既定の資源</summary>
    internal static Stream? Win32Resources(
        CSharpCommandLineArguments parsed,
        CSharpCompilation compilation
    )
    {
        if (parsed.Win32ResourceFile is { } file)
        {
            return File.OpenRead(file);
        }

        using var manifest = parsed.Win32Manifest is { } path ? File.OpenRead(path) : null;
        using var icon = parsed.Win32Icon is { } iconPath ? File.OpenRead(iconPath) : null;
        return compilation.CreateDefaultWin32Resources(
            versionResource: true,
            parsed.NoWin32Manifest,
            manifest,
            icon
        );
    }

    /// <summary>csc と同じ順の pdb に埋め込む text</summary>
    /// <remarks>
    /// `/embed` の file と、埋め込む source の `#line` が指す file を先に並べ、generator が生成した source をすべて後ろに足す。
    /// csc は generator の出力を `/embed` の有無に関わらず埋め込む。compilation の source は編集後の木の text を使う
    /// </remarks>
    internal static ImmutableArray<EmbeddedText> EmbeddedTexts(
        CSharpCommandLineArguments parsed,
        CSharpCompilation compilation
    )
    {
        var generated = compilation.SyntaxTrees.Skip(parsed.SourceFiles.Length);
        if (parsed.EmbeddedFiles.IsDefaultOrEmpty)
        {
            return
            [
                .. generated.Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText())),
            ];
        }

        var ordered = parsed
            .EmbeddedFiles.Select(file => file.Path)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var embedded = ordered.ToHashSet(StringComparer.Ordinal);
        var listed = new HashSet<string>(embedded, StringComparer.Ordinal);
        var trees = new Dictionary<string, SyntaxTree>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees.Take(parsed.SourceFiles.Length))
        {
            if (!embedded.Contains(tree.FilePath) || !trees.TryAdd(tree.FilePath, tree))
            {
                continue;
            }

            ordered.AddRange(
                LineTargets(tree, compilation.Options.SourceReferenceResolver).Where(listed.Add)
            );
        }

        return
        [
            .. ordered.Select(path =>
                trees.TryGetValue(path, out var tree)
                    ? EmbeddedText.FromSource(path, tree.GetText())
                    : FromFile(path, parsed.ChecksumAlgorithm)
            ),
            .. generated.Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText())),
        ];
    }

    /// <summary>有効な `#line` が指す file の解決した path。csc と同じく `#line (…) - (…)` の形は含めない</summary>
    private static IEnumerable<string> LineTargets(
        SyntaxTree tree,
        SourceReferenceResolver? resolver
    ) =>
        tree.GetRoot()
            .DescendantTrivia()
            .Where(trivia => trivia.IsKind(SyntaxKind.LineDirectiveTrivia))
            .Select(trivia => (LineDirectiveTriviaSyntax)trivia.GetStructure()!)
            .Where(directive => directive.IsActive && !directive.ContainsDiagnostics)
            .Select(directive => directive.File.Value as string)
            .OfType<string>()
            .Select(path => resolver?.ResolveReference(path, tree.FilePath))
            .OfType<string>();

    /// <summary>compilation の source でない file の、csc と同じ checksum の算法での埋め込む text</summary>
    private static EmbeddedText FromFile(string path, SourceHashAlgorithm checksum)
    {
        using var stream = File.OpenRead(path);
        return EmbeddedText.FromStream(path, stream, checksum);
    }
}
