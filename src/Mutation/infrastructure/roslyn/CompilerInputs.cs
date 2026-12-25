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
    internal static IReadOnlyList<string> Read(CSharpCommandLineArguments arguments, IReadOnlyList<string> rawArguments, string baseDirectory)
    {
        IEnumerable<string?> declared =
        [
            .. arguments.SourceFiles.Select(file => file.Path),
            .. arguments.AdditionalFiles.Select(file => file.Path),
            .. arguments.EmbeddedFiles.Select(file => file.Path),
            .. arguments.AnalyzerConfigPaths,
            .. arguments.MetadataReferences.Select(reference => reference.Reference),
            .. arguments.AnalyzerReferences.Select(reference => reference.FilePath),
            .. ResourcePaths(rawArguments),
            arguments.Win32ResourceFile,
            arguments.Win32Icon,
            arguments.Win32Manifest,
            arguments.CompilationOptions.CryptoKeyFile,
        ];
        return
        [
            .. declared
                .Where(path => !string.IsNullOrEmpty(path))
                .Select(path => Path.GetFullPath(path!, baseDirectory))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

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
