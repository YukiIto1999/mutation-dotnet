using Mutation.Domain;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の写し一つと実行のたびに元の内容へ戻す記録</summary>
/// <remarks>
/// テストが自分の出力 directory に file を書く可能性
/// 変異の実行が残した file は次の実行の入力になるので差し替えた assembly 以外も復元の対象
/// 内容か権限が変わった file と directory・消えたもの・増えたもの・別の種類に置き換わったものも復元の対象
/// 写しは link を持たないので実行の後にある link はテストが作ったもの
/// 写しの外を指し得るので辿らずに link だけを消す処理
/// 前のテストの実行が残した socket や名前付き pipe を長さ 0 の file として写す処理
/// 長さ 0 の file は写す元を開かずに複写(開くと失敗するか書き手を待って停止)
/// </remarks>
internal sealed class SwapLane
{
    /// <summary>配備済みのテスト出力の directory</summary>
    private readonly string source;

    /// <summary>link をたどった写す元と写した直後の状態(写した file の絶対 path ごと)</summary>
    private readonly Dictionary<string, (string Source, FileState? State)> files = new(
        StringComparer.Ordinal
    );

    /// <summary>写した directory の絶対 path ごとの権限(写しの directory も対象)</summary>
    private readonly Dictionary<string, UnixFileMode> directories = new(StringComparer.Ordinal);

    /// <summary>テスト出力の写しの作成</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="output">写しになるまだ無い directory の絶対 path</param>
    /// <param name="results">worker が実行の結果を書く directory(置き場は写しの外)</param>
    public SwapLane(string testOutput, string output, string results)
    {
        source = testOutput;
        Output = Path.GetFullPath(output);
        Results = results;
        string[] copied =
        [
            Output,
            .. Directory
                .EnumerateDirectories(source, "*", SearchOption.AllDirectories)
                .Select(Placed),
        ];
        foreach (var path in copied)
        {
            directories.Add(path, Directory.CreateDirectory(path).UnixFileMode);
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            // 指す先の無い link はテストから見ても内容を持たないので写す対象外
            if (Origin(new FileInfo(file)) is { } origin)
            {
                Copy(origin, Placed(file));
            }
        }
    }

    /// <summary>テスト出力の写しの directory</summary>
    public string Output { get; }

    /// <summary>worker が実行の結果を書く directory</summary>
    public string Results { get; }

    /// <summary>変異で変わる assembly と pdb を写しに配置する処理</summary>
    /// <remarks>
    /// pdb を置き換えるのは build が assembly の隣に配備した場所だけ
    /// build が置かなかった場所に足すと file を数えるテストの結末が変化
    /// </remarks>
    /// <param name="outputs">検査器が書いた assembly と配備先(空なら元の内容のまま)</param>
    public void Put(IReadOnlyList<CompiledAssembly> outputs)
    {
        foreach (var output in outputs)
        {
            foreach (var assembly in output.Deployed.Select(Placed))
            {
                Replace(output.Assembly, assembly);
                if (
                    output.Symbols is { } symbols
                    && Path.ChangeExtension(assembly, ".pdb") is var deployed
                    && files.ContainsKey(deployed)
                )
                {
                    Replace(symbols, deployed);
                }
            }
        }
    }

    /// <summary>写しを配備済みのテスト出力と同じ内容に戻して実行の結果を消す処理</summary>
    public void Restore()
    {
        TestLeftovers.Discard(Results);
        if (TestLeftovers.Entry(Output) is { } output)
        {
            Prune(output);
        }

        foreach (var directory in directories.Keys)
        {
            Directory.CreateDirectory(directory);
        }

        foreach (var (path, (origin, state)) in files.ToArray())
        {
            // 長さを保って書き換えて更新時刻を戻すテストもあるので状態が同じ file は内容も比較の対象
            if (
                state is not { } copied
                || copied != FileState.Of(path)
                || (copied.Length > 0 && !FileContents.Same(origin, path))
            )
            {
                Copy(origin, path);
            }
        }
    }

    /// <summary>写していないもの・写したものと種類の違うものの除去(directory は中も調べる対象)</summary>
    /// <param name="entry">写しの directory かその中のもの</param>
    private void Prune(FileSystemInfo entry)
    {
        switch (entry)
        {
            case { LinkTarget: null }
            and DirectoryInfo directory
                when directories.TryGetValue(directory.FullName, out var mode):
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
                TestLeftovers.Discard(entry);
                break;
        }
    }

    /// <summary>写しの file 一つの置き換え</summary>
    private void Replace(string content, string path)
    {
        File.Delete(path);
        File.Copy(content, path);

        // 置いた file の状態が元と同じでも復元で必ず行う写し直し
        files[path] = files[path] with
        {
            State = null,
        };
    }

    /// <summary>配備済みのテスト出力からの file 一つの写しと写した状態の記録</summary>
    private void Copy(string origin, string path)
    {
        File.Delete(path);
        var original = new FileInfo(origin);
        if (original.Length > 0)
        {
            File.Copy(origin, path);
        }
        else
        {
            File.Create(path).Dispose();
            File.SetLastWriteTimeUtc(path, original.LastWriteTimeUtc);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, original.UnixFileMode);
            }
        }

        files[path] = (origin, FileState.Of(path));
    }

    /// <summary>
    /// file の絶対 path(link なら最後に指す先のもの)
    /// 指す先の無い link と循環する link では不在
    /// </summary>
    private static string? Origin(FileInfo file)
    {
        try
        {
            return file.ResolveLinkTarget(returnFinalTarget: true) switch
            {
                null => file.FullName,
                { Exists: true } target => target.FullName,
                _ => null,
            };
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>配備済みのテスト出力の path に対応する写しの中の絶対 path</summary>
    private string Placed(string deployed) =>
        Path.Combine(Output, Path.GetRelativePath(source, deployed));

    /// <summary>内容の他にテストが見分けられる file の状態</summary>
    /// <param name="Length">長さ</param>
    /// <param name="Written">更新時刻</param>
    /// <param name="Mode">権限</param>
    private readonly record struct FileState(long Length, DateTime Written, UnixFileMode Mode)
    {
        /// <summary>file の今の状態(file が無ければ不在)</summary>
        public static FileState? Of(string path) =>
            new FileInfo(path) is { Exists: true } file
                ? new FileState(file.Length, file.LastWriteTimeUtc, file.UnixFileMode)
                : null;
    }
}
