using System.Buffers;
using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の写し一つと、実行のたびに元の内容へ戻す記録</summary>
/// <remarks>
/// テストは自分の出力 directory に file を書くことがある。変異の実行が残した file は次の実行の入力になるので、差し替えた assembly だけでなく、
/// 内容か権限が変わった file と directory、消えたもの、増えたもの、別の種類に置き換わったものも戻す。
/// 写しは link を持たないので、実行の後にある link はテストが作ったものである。写しの外を指し得るので、辿らずに link だけを消す
/// </remarks>
internal sealed class SwapLane
{
    /// <summary>内容の照合で一度に読む長さ</summary>
    private const int ComparedBytes = 128 * 1024;

    /// <summary>配備済みのテスト出力の directory</summary>
    private readonly string source;

    /// <summary>写した file の絶対 path ごとの、写した元と、写した直後の状態</summary>
    private readonly Dictionary<string, (string Source, FileState? State)> files = new(StringComparer.Ordinal);

    /// <summary>写した directory の絶対 path ごとの権限。写しの directory を含む</summary>
    private readonly Dictionary<string, UnixFileMode> directories = new(StringComparer.Ordinal);

    /// <summary>テスト出力の写しの作成</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="output">写しになる、まだ無い directory の絶対 path</param>
    /// <param name="results">worker が実行の結果を書く directory。写しの外に置く</param>
    public SwapLane(string testOutput, string output, string results)
    {
        source = testOutput;
        Output = Path.GetFullPath(output);
        Results = results;
        string[] copied = [Output, .. Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).Select(Placed)];
        foreach (var path in copied)
        {
            directories.Add(path, Directory.CreateDirectory(path).UnixFileMode);
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            Copy(file, Placed(file));
        }
    }

    /// <summary>テスト出力の写しの directory</summary>
    public string Output { get; }

    /// <summary>worker が実行の結果を書く directory</summary>
    public string Results { get; }

    /// <summary>変異で変わる assembly と pdb の、写しへの配置</summary>
    /// <remarks>pdb は、build が assembly の隣に配備した場所でだけ置き換える。build が置かなかった場所に足すと、file を数えるテストの結末が変わる</remarks>
    /// <param name="outputs">検査器が書いた assembly と配備先。空なら元の内容のまま</param>
    public void Put(IReadOnlyList<CompiledAssembly> outputs)
    {
        foreach (var output in outputs)
        {
            foreach (var assembly in output.Deployed.Select(Placed))
            {
                Replace(output.Assembly, assembly);
                if (output.Symbols is { } symbols && Path.ChangeExtension(assembly, ".pdb") is var deployed && files.ContainsKey(deployed))
                {
                    Replace(symbols, deployed);
                }
            }
        }
    }

    /// <summary>写しを配備済みのテスト出力と同じ内容に戻し、実行の結果を消す</summary>
    public void Restore()
    {
        Discard(Results);
        if (Entry(Output) is { } output)
        {
            Prune(output);
        }

        foreach (var directory in directories.Keys)
        {
            Directory.CreateDirectory(directory);
        }

        foreach (var (path, (origin, state)) in files.ToArray())
        {
            // 長さを保って書き換え、更新時刻を戻すテストもあるので、状態が同じ file は内容も比べる
            if (state != FileState.Of(path) || !SameContent(origin, path))
            {
                Copy(origin, path);
            }
        }
    }

    /// <summary>種類を問わない、path にあるものの除去。directory の権限が外されていても消し、link は辿らずに link だけを消す</summary>
    /// <param name="path">消すものの絶対 path。何も無くてもよい</param>
    public static void Discard(string path)
    {
        if (Entry(path) is { } entry)
        {
            Discard(entry);
        }
    }

    /// <summary>種類を問わない、一つのものの除去</summary>
    private static void Discard(FileSystemInfo entry)
    {
        if (entry is DirectoryInfo { LinkTarget: null } directory)
        {
            if (!OperatingSystem.IsWindows())
            {
                directory.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            }

            foreach (var inner in directory.EnumerateFileSystemInfos())
            {
                Discard(inner);
            }
        }

        entry.Delete();
    }

    /// <summary>path にあるもの。指す先の無い link も見つける。何も無ければ不在</summary>
    private static FileSystemInfo? Entry(string path) =>
        new DirectoryInfo(Path.GetDirectoryName(path)!) is { Exists: true } parent
            ? parent.EnumerateFileSystemInfos().FirstOrDefault(entry => entry.Name == Path.GetFileName(path))
            : null;

    /// <summary>写していないものと、写したものと種類の違うものの除去。directory は中も調べる</summary>
    /// <param name="entry">写しの directory か、その中のもの</param>
    private void Prune(FileSystemInfo entry)
    {
        switch (entry)
        {
            case { LinkTarget: null } and DirectoryInfo directory when directories.TryGetValue(directory.FullName, out var mode):
                if (!OperatingSystem.IsWindows())
                {
                    directory.UnixFileMode = mode;
                }

                foreach (var inner in directory.EnumerateFileSystemInfos())
                {
                    Prune(inner);
                }

                break;
            case { LinkTarget: null } and FileInfo file when files.ContainsKey(file.FullName):
                break;
            default:
                Discard(entry);
                break;
        }
    }

    /// <summary>写しの file 一つの置き換え</summary>
    private void Replace(string content, string path)
    {
        File.Delete(path);
        File.Copy(content, path);

        // 置いた file の状態が元と同じでも、復元で必ず写し直す
        files[path] = files[path] with { State = null };
    }

    /// <summary>配備済みのテスト出力からの file 一つの写しと、写した状態の記録</summary>
    private void Copy(string origin, string path)
    {
        File.Delete(path);
        File.Copy(origin, path);
        files[path] = (origin, FileState.Of(path));
    }

    /// <summary>長さの等しい二つの file の内容が等しいか</summary>
    private static bool SameContent(string left, string right)
    {
        using var a = File.OpenHandle(left, options: FileOptions.SequentialScan);
        using var b = File.OpenHandle(right, options: FileOptions.SequentialScan);
        var buffer = ArrayPool<byte>.Shared.Rent(2 * ComparedBytes);
        try
        {
            var x = buffer.AsSpan(0, ComparedBytes);
            var y = buffer.AsSpan(ComparedBytes, ComparedBytes);
            for (var offset = 0L; ;)
            {
                var read = RandomAccess.Read(a, x, offset);
                if (read != RandomAccess.Read(b, y, offset) || !x[..read].SequenceEqual(y[..read]))
                {
                    return false;
                }

                if (read == 0)
                {
                    return true;
                }

                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>配備済みのテスト出力の path の、写しの中の絶対 path</summary>
    private string Placed(string deployed) => Path.Combine(Output, Path.GetRelativePath(source, deployed));

    /// <summary>内容の他に、テストが見分けられる file の状態</summary>
    /// <param name="Length">長さ</param>
    /// <param name="Written">更新時刻</param>
    /// <param name="Mode">権限</param>
    private readonly record struct FileState(long Length, DateTime Written, UnixFileMode Mode)
    {
        /// <summary>file の今の状態。file が無ければ不在</summary>
        public static FileState? Of(string path) =>
            new FileInfo(path) is { Exists: true } file ? new FileState(file.Length, file.LastWriteTimeUtc, file.UnixFileMode) : null;
    }
}
