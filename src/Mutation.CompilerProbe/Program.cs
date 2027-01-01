using System.Runtime.CompilerServices;
using System.Runtime.Loader;

[assembly: InternalsVisibleTo("Mutation.Tests")]

namespace Mutation.CompilerProbe;

/// <summary>
/// 記録された csc と同じ Roslyn と analyzer を使う検査器の入口
/// 編集を当てた compilation の error を答えて受け入れた編集の出力を書く処理
/// </summary>
internal static class Program
{
    /// <summary>引数の directory の Roslyn を読む設定と標準入出力での要求への応答の繰り返し</summary>
    /// <remarks>
    /// Roslyn は deps に無いので既定の読込文脈が見つけられない名前を引数の directory から読む設定
    /// generator や analyzer が標準出力へ書いても応答と混ざらないよう応答には元の標準出力を使い Console の出力は標準エラーへ向ける設定
    /// </remarks>
    /// <param name="args">記録された csc の dll を置いた directory</param>
    /// <returns>入力の終わりで 0(引数の誤りで 2)</returns>
    private static async Task<int> Main(string[] args)
    {
        if (args is not [var compilerDirectory] || !Directory.Exists(compilerDirectory))
        {
            await Console
                .Error.WriteLineAsync("usage: Mutation.CompilerProbe <csc の directory>")
                .ConfigureAwait(false);
            return 2;
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name is { } simple
            && Path.Combine(compilerDirectory, simple + ".dll") is var path
            && File.Exists(path)
                ? context.LoadFromAssemblyPath(path)
                : null;
        using var responses = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        Console.SetOut(Console.Error);
        return await ProbeLoop
            .RunAsync(Console.In, responses, CancellationToken.None)
            .ConfigureAwait(false);
    }
}
