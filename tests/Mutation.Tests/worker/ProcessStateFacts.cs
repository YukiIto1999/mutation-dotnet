extern alias mutationWorker;

using mutationWorker::Mutation.Worker;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>static field の外の状態の観測の検査</summary>
public sealed class ProcessStateFacts
{
    /// <summary>テスト出力の中の変化が観測に現れ元に戻せば同じ値に戻ること</summary>
    /// <param name="change">テスト出力の中の変化</param>
    [Test]
    [Arguments("add")]
    [Arguments("write")]
    [Arguments("lock")]
    [Arguments("retarget")]
    public async Task A_change_below_the_test_output_is_observed(string change)
    {
        using var output = new Output();
        var before = output.Read();

        Action undo = change switch
        {
            "add" => output.Add("inner/added.txt"),
            "write" => output.Write("inner/data.txt", "changed"),
            "lock" => output.Allow("inner", UnixFileMode.None),
            _ => output.Link("link", output.PathOf("inner")),
        };
        output.Touch();
        await Assert.That(output.Read()).IsNotEqualTo(before);
        undo();
        output.Touch();

        await Assert.That(output.Read()).IsEqualTo(before);
    }

    /// <summary>directory を指す link の中へは入らず自分の祖先を指す link が並んでいても観測が終わること</summary>
    [Test]
    public async Task Links_to_directories_are_not_entered()
    {
        using var output = new Output();
        output.Link("first", output.Root);
        output.Link("second", output.Root);
        output.Touch();
        var before = output.Read();

        await File.WriteAllTextAsync(Path.Combine(output.Outside, "added.txt"), "outside");

        await Assert.That(output.Read()).IsEqualTo(before);
    }

    /// <summary>外の directory を指す link と file と directory を持つテスト出力</summary>
    private sealed class Output : IDisposable
    {
        /// <summary>directory の元の権限</summary>
        private const UnixFileMode OwnerOnly =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        /// <summary>戻した状態の更新時刻</summary>
        private static readonly DateTime Settled = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>テスト出力と外の directory を持つ directory</summary>
        private readonly string scratch = Directory
            .CreateTempSubdirectory("process-state-facts")
            .FullName;

        /// <summary>テスト出力の directory の観測</summary>
        private readonly ProcessProbe probe;

        /// <summary>directory と file と link の用意</summary>
        public Output()
        {
            Root = Directory.CreateDirectory(Path.Combine(scratch, "output")).FullName;
            Outside = Directory.CreateDirectory(Path.Combine(scratch, "outside")).FullName;
            Directory.CreateDirectory(PathOf("inner"));
            Allow("inner", OwnerOnly);
            File.WriteAllText(PathOf("inner/data.txt"), "data");
            Link("link", Outside);
            Touch();
            probe = ProcessState
                .Probes(PathOf("Tests.dll"))
                .Single(found => found.Name == "<test output directory>");
        }

        /// <summary>テスト出力の directory</summary>
        public string Root { get; }

        /// <summary>テスト出力の外にある directory (link の指す先)</summary>
        public string Outside { get; }

        /// <summary>今の観測の値</summary>
        public ulong Read() => probe.Read();

        /// <summary>テスト出力の中の絶対 path</summary>
        public string PathOf(string relative) => Path.Combine(Root, relative);

        /// <summary>file を足す処理 (戻り値はそれを消す操作)</summary>
        public Action Add(string relative)
        {
            File.WriteAllText(PathOf(relative), "");
            return () => File.Delete(PathOf(relative));
        }

        /// <summary>file を書き換える処理 (戻り値は元の内容へ戻す操作)</summary>
        public Action Write(string relative, string content)
        {
            var original = File.ReadAllText(PathOf(relative));
            File.WriteAllText(PathOf(relative), content);
            return () => File.WriteAllText(PathOf(relative), original);
        }

        /// <summary>directory の権限を変える処理 (戻り値は所有者だけの権限へ戻す操作)</summary>
        public Action Allow(string relative, UnixFileMode mode)
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(PathOf(relative), mode);
            }

            return () => Allow(relative, OwnerOnly);
        }

        /// <summary>directory を指す link を置き直す処理 (戻り値は元の指す先へ戻す操作)</summary>
        public Action Link(string relative, string target)
        {
            var original = new DirectoryInfo(PathOf(relative)).LinkTarget;
            File.Delete(PathOf(relative));
            Directory.CreateSymbolicLink(PathOf(relative), target);
            return () => Link(relative, original!);
        }

        /// <summary>読める全ての更新時刻を同じ値に揃える処理</summary>
        public void Touch()
        {
            var readable = new EnumerationOptions { AttributesToSkip = 0 };
            foreach (
                var entry in new[] { PathOf("inner"), Root }.SelectMany(directory =>
                    new DirectoryInfo(directory).EnumerateFileSystemInfos("*", readable)
                )
            )
            {
                entry.LastWriteTimeUtc = Settled;
            }
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(scratch, recursive: true);
    }
}
