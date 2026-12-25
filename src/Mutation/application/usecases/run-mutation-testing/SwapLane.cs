using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の写し一つと、実行のたびに元の内容へ戻す記録</summary>
/// <remarks>
/// テストは自分の出力 directory に file を書くことがある。変異の実行が残した file は次の実行の入力になるので、差し替えた assembly だけでなく、
/// 長さか更新時刻が変わった file、消えた file、増えた file と directory も戻す
/// </remarks>
internal sealed class SwapLane
{
    /// <summary>配備済みのテスト出力の directory</summary>
    private readonly string source;

    /// <summary>写した file の、写しの中の相対 path ごとの長さと更新時刻</summary>
    private readonly Dictionary<string, (long Length, DateTime Written)> files = new(StringComparer.Ordinal);

    /// <summary>写した directory の相対 path。親を先に並べる</summary>
    private readonly string[] directories;

    /// <summary>テスト出力の写しの作成</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="directory">写しと実行の結果を置く、まだ無い directory</param>
    public SwapLane(string testOutput, string directory)
    {
        source = testOutput;
        Output = Path.Combine(directory, "output");
        Results = Path.Combine(directory, "results");
        Directory.CreateDirectory(Output);
        directories = [.. Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(source, path)).Order(StringComparer.Ordinal)];
        foreach (var relative in directories)
        {
            Directory.CreateDirectory(Path.Combine(Output, relative));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            Copy(Path.GetRelativePath(source, file));
        }
    }

    /// <summary>テスト出力の写しの directory</summary>
    public string Output { get; }

    /// <summary>worker が実行の結果を書く directory。写しの外に置く</summary>
    public string Results { get; }

    /// <summary>変異で変わる assembly と pdb の、写しへの配置</summary>
    /// <param name="outputs">検査器が書いた assembly と配備先。空なら元の内容のまま</param>
    public void Put(IReadOnlyList<CompiledAssembly> outputs)
    {
        foreach (var output in outputs)
        {
            foreach (var deployed in output.Deployed)
            {
                var assembly = Path.GetRelativePath(source, deployed);
                Replace(output.Assembly, assembly);
                Replace(output.Symbols, Path.ChangeExtension(assembly, ".pdb"));
            }
        }
    }

    /// <summary>写しを配備済みのテスト出力と同じ内容に戻し、実行の結果を消す</summary>
    public void Restore()
    {
        if (Directory.Exists(Results))
        {
            Directory.Delete(Results, recursive: true);
        }

        // 増えた directory の中の directory は、親と一緒に消えている
        var known = directories.ToHashSet(StringComparer.Ordinal);
        string[] added = [.. Directory.EnumerateDirectories(Output, "*", SearchOption.AllDirectories).Where(path => !known.Contains(Path.GetRelativePath(Output, path)))];
        foreach (var directory in added.Where(Directory.Exists))
        {
            Directory.Delete(directory, recursive: true);
        }

        foreach (var relative in directories)
        {
            Directory.CreateDirectory(Path.Combine(Output, relative));
        }

        foreach (var file in Directory.EnumerateFiles(Output, "*", SearchOption.AllDirectories).Where(path => !files.ContainsKey(Path.GetRelativePath(Output, path))).ToArray())
        {
            File.Delete(file);
        }

        foreach (var relative in files.Where(pair => State(pair.Key) != pair.Value).Select(pair => pair.Key).ToArray())
        {
            Copy(relative);
        }
    }

    /// <summary>写しの file 一つの置き換え。置く file が不在なら消す</summary>
    private void Replace(string? content, string relative)
    {
        var path = Path.Combine(Output, relative);
        File.Delete(path);
        if (content is not null)
        {
            File.Copy(content, path);
        }

        // 置いた file の長さと更新時刻が元と同じでも、復元で必ず写し直す
        if (files.ContainsKey(relative))
        {
            files[relative] = default;
        }
    }

    /// <summary>配備済みのテスト出力からの file 一つの写しと、写した状態の記録</summary>
    private void Copy(string relative)
    {
        var path = Path.Combine(Output, relative);
        File.Delete(path);
        File.Copy(Path.Combine(source, relative), path);
        files[relative] = State(relative)!.Value;
    }

    /// <summary>写しの file の長さと更新時刻。無ければ不在</summary>
    private (long Length, DateTime Written)? State(string relative) =>
        new FileInfo(Path.Combine(Output, relative)) is { Exists: true } file ? (file.Length, file.LastWriteTimeUtc) : null;
}
