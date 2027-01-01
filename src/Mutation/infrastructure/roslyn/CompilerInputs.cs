using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>csc の引数が指す入力の file</summary>
internal static class CompilerInputs
{
    /// <summary>csc 呼び出しの入力のうち内容が生成物の振る舞いへ届く file の絶対 path</summary>
    /// <remarks>
    /// ソース・additional file・embed する file・analyzer config・参照する assembly・analyzer と generator
    /// resource・Win32 の resource と icon と manifest・署名の鍵
    /// </remarks>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>役ごとに並べた絶対 path(複数の役で渡した file は重複)</returns>
    internal static IEnumerable<string> Read(
        CSharpCommandLineArguments arguments,
        string baseDirectory
    ) =>
        Sources(arguments, baseDirectory)
            .Concat(References(arguments, baseDirectory))
            .Concat(Auxiliary(arguments, baseDirectory));

    /// <summary>compile するソースの絶対 path</summary>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>引数の順の絶対 path</returns>
    internal static IEnumerable<string> Sources(
        CSharpCommandLineArguments arguments,
        string baseDirectory
    ) => Absolute(arguments.SourceFiles.Select(file => file.Path), baseDirectory);

    /// <summary>参照する assembly の絶対 path</summary>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>引数の順の絶対 path</returns>
    internal static IEnumerable<string> References(
        CSharpCommandLineArguments arguments,
        string baseDirectory
    ) =>
        Absolute(
            arguments.MetadataReferences.Select(reference => reference.Reference),
            baseDirectory
        );

    /// <summary>compile するソースと参照する assembly のほかに csc が読む file の絶対 path</summary>
    /// <remarks>
    /// 同じ file が二つの役で渡される可能性
    /// 参照する assembly を resource にも渡した場合はその path をここでも列挙
    /// embed する file が compile するソースなら compilation の text を埋め込むので除外
    /// </remarks>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>役ごとに並べた絶対 path(複数の役で渡した file は重複)</returns>
    internal static IEnumerable<string> Auxiliary(
        CSharpCommandLineArguments arguments,
        string baseDirectory
    ) =>
        Absolute(
                [
                    .. arguments.AdditionalFiles.Select(file => file.Path),
                    .. arguments.AnalyzerConfigPaths,
                    .. arguments.AnalyzerReferences.Select(reference => reference.FilePath),
                    .. arguments.ManifestResourceArguments.Select(resource => resource.FullPath),
                    arguments.Win32ResourceFile,
                    arguments.Win32Icon,
                    arguments.Win32Manifest,
                    arguments.CompilationOptions.CryptoKeyFile,
                ],
                baseDirectory
            )
            .Concat(
                Absolute(arguments.EmbeddedFiles.Select(file => file.Path), baseDirectory)
                    .Except(Sources(arguments, baseDirectory), StringComparer.Ordinal)
            );

    /// <summary>空でない path の絶対 path</summary>
    private static IEnumerable<string> Absolute(IEnumerable<string?> paths, string baseDirectory) =>
        paths
            .Where(path => !string.IsNullOrEmpty(path))
            .Select(path => Path.GetFullPath(path!, baseDirectory));
}
