using System.Runtime.Loader;

namespace Mutation.CompilerProbe;

/// <summary>記録された csc と同じ Roslyn で、編集した文書の compile の診断を答える検査器の入口</summary>
internal static class Program
{
    /// <summary>引数の directory の Roslyn を読む設定と、標準入出力での要求への応答の繰り返し</summary>
    /// <remarks>
    /// Roslyn は deps に無いので、既定の読込文脈が見つけられない名前を引数の directory から読む。
    /// generator や analyzer が標準出力へ書いても応答と混ざらないよう、応答には元の標準出力を使い、Console の出力は標準エラーへ向ける
    /// </remarks>
    /// <param name="args">記録された csc の dll を置いた directory</param>
    /// <returns>入力の終わりで 0、引数の誤りで 2</returns>
    private static int Main(string[] args)
    {
        if (args is not [var compilerDirectory] || !Directory.Exists(compilerDirectory))
        {
            Console.Error.WriteLine("usage: Mutation.CompilerProbe <csc の directory>");
            return 2;
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name is { } simple && Path.Combine(compilerDirectory, simple + ".dll") is var path && File.Exists(path)
                ? context.LoadFromAssemblyPath(path)
                : null;
        using var responses = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        Console.SetOut(Console.Error);
        return ProbeLoop.Run(Console.In, responses);
    }
}
