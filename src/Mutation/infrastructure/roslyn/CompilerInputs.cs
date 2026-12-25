using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>csc の引数が指す入力の file</summary>
internal static class CompilerInputs
{
    /// <summary>csc 呼び出しの入力のうち、内容が生成物の振る舞いへ届く file の、重複のない絶対 path の列</summary>
    /// <remarks>ソース、additional file、embed する file、analyzer config、参照する assembly、analyzer と generator、resource、Win32 の resource と icon と manifest、署名の鍵</remarks>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="rawArguments">csc の引数の文字列。解釈の結果に path が出ない resource の指定を読む</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>並べ替えた絶対 path の列</returns>
    internal static IReadOnlyList<string> Read(CSharpCommandLineArguments arguments, IReadOnlyList<string> rawArguments, string baseDirectory) =>
    [
        .. Sources(arguments, baseDirectory)
            .Concat(References(arguments, baseDirectory))
            .Concat(Auxiliary(arguments, rawArguments, baseDirectory))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>compile するソースの絶対 path</summary>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>引数の順の絶対 path</returns>
    internal static IEnumerable<string> Sources(CSharpCommandLineArguments arguments, string baseDirectory) =>
        Absolute(arguments.SourceFiles.Select(file => file.Path), baseDirectory);

    /// <summary>参照する assembly の絶対 path</summary>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>引数の順の絶対 path</returns>
    internal static IEnumerable<string> References(CSharpCommandLineArguments arguments, string baseDirectory) =>
        Absolute(arguments.MetadataReferences.Select(reference => reference.Reference), baseDirectory);

    /// <summary>compile するソースと参照する assembly のほかに csc が読む file の絶対 path</summary>
    /// <remarks>
    /// 同じ file が二つの役で渡されることがある。参照する assembly を resource にも渡せば、ここにもその path が出る。
    /// embed する file は、compile するソースなら compilation の text を埋め込むので除く
    /// </remarks>
    /// <param name="arguments">解釈した csc の引数</param>
    /// <param name="rawArguments">csc の引数の文字列。解釈の結果に path が出ない resource の指定を読む</param>
    /// <param name="baseDirectory">相対 path の基準にする project の directory</param>
    /// <returns>役ごとに並べた絶対 path。複数の役で渡した file は重複する</returns>
    internal static IEnumerable<string> Auxiliary(CSharpCommandLineArguments arguments, IReadOnlyList<string> rawArguments, string baseDirectory) =>
        Absolute(
        [
            .. arguments.AdditionalFiles.Select(file => file.Path),
            .. arguments.AnalyzerConfigPaths,
            .. arguments.AnalyzerReferences.Select(reference => reference.FilePath),
            .. ResourcePaths(rawArguments),
            arguments.Win32ResourceFile,
            arguments.Win32Icon,
            arguments.Win32Manifest,
            arguments.CompilationOptions.CryptoKeyFile,
        ], baseDirectory)
            .Concat(Absolute(arguments.EmbeddedFiles.Select(file => file.Path), baseDirectory).Except(Sources(arguments, baseDirectory), StringComparer.Ordinal));

    /// <summary>空でない path の絶対 path</summary>
    private static IEnumerable<string> Absolute(IEnumerable<string?> paths, string baseDirectory) =>
        paths.Where(path => !string.IsNullOrEmpty(path)).Select(path => Path.GetFullPath(path!, baseDirectory));

    /// <summary>csc の引数に指定された resource の file の path</summary>
    private static IEnumerable<string> ResourcePaths(IReadOnlyList<string> rawArguments)
    {
        foreach (var argument in rawArguments)
        {
            var separator = argument.IndexOf(':', StringComparison.Ordinal);
            if (argument.Length < 2 || argument[0] is not ('/' or '-') || separator < 0)
            {
                continue;
            }

            if (argument[1..separator] is "resource" or "res" or "linkresource" or "linkres")
            {
                yield return argument[(separator + 1)..].Split(',')[0].Trim('"');
            }
        }
    }
}
