using Mutation.Application;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>テストのコードが書いた場所を残されたものの種類と権限によらず除去する処理の検査</summary>
public sealed class TestLeftoversFacts : IDisposable
{
    /// <summary>検査ごとの作業領域</summary>
    private readonly string root = Directory.CreateTempSubdirectory("leftovers-facts-").FullName;

    /// <inheritdoc />
    public void Dispose() => _ = TestLeftovers.TryDiscard(root);

    /// <summary>途中で終わったテストが権限を外したまま残した directory も中身ごと消えること</summary>
    [Test]
    public async Task A_directory_a_test_locked_is_removed_with_its_contents()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var outer = Path.Combine(root, "outer");
        var inner = Directory.CreateDirectory(Path.Combine(outer, "inner")).FullName;
        await File.WriteAllTextAsync(Path.Combine(inner, "entry.bin"), "kept");
        File.SetUnixFileMode(Path.Combine(inner, "entry.bin"), UnixFileMode.None);
        File.SetUnixFileMode(inner, UnixFileMode.None);
        File.SetUnixFileMode(outer, UnixFileMode.UserRead);

        await Assert.That(TestLeftovers.TryDiscard(outer)).IsNull();
        await Assert.That(Directory.EnumerateFileSystemEntries(root)).IsEmpty();
    }

    /// <summary>外を指す link は消す場所の中にあっても消す場所そのものでも link だけが消えて指す先は残ること</summary>
    /// <param name="nested">消す directory の中に link があるか</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_link_is_removed_without_what_it_points_to(bool nested)
    {
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "input.txt"), "kept");
        var discarded = Path.Combine(root, "discarded");
        Directory.CreateSymbolicLink(
            nested
                ? Path.Combine(Directory.CreateDirectory(discarded).FullName, "link")
                : discarded,
            outside
        );

        TestLeftovers.Discard(discarded);

        await Assert.That(Directory.EnumerateFileSystemEntries(root)).IsEquivalentTo([outside]);
        await Assert
            .That(await File.ReadAllTextAsync(Path.Combine(outside, "input.txt")))
            .IsEqualTo("kept");
    }

    /// <summary>指す先の無い link は消え何も無い path は成功として扱うこと</summary>
    [Test]
    public async Task A_dangling_link_is_removed_and_a_missing_path_is_accepted()
    {
        var link = Path.Combine(root, "dangling");
        File.CreateSymbolicLink(link, Path.Combine(root, "missing"));

        await Assert.That(TestLeftovers.TryDiscard(link)).IsNull();
        await Assert.That(Directory.EnumerateFileSystemEntries(root)).IsEmpty();
        await Assert.That(TestLeftovers.TryDiscard(link)).IsNull();
    }

    /// <summary>見つけた後に並行する片付けが先に消したものも消えたものとして扱うこと</summary>
    /// <param name="inside">見つけたものが先に消えた directory の中の file か</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task What_another_cleanup_removed_first_is_accepted(bool inside)
    {
        var outer = Directory.CreateDirectory(Path.Combine(root, "outer"));
        await File.WriteAllTextAsync(Path.Combine(outer.FullName, "entry.bin"), "kept");
        FileSystemInfo found = inside ? outer.EnumerateFiles().Single() : outer;
        Directory.Delete(outer.FullName, recursive: true);

        TestLeftovers.Discard(found);

        await Assert.That(Directory.EnumerateFileSystemEntries(root)).IsEmpty();
    }
}
