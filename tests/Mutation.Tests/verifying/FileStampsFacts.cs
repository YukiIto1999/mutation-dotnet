using Mutation.Domain;
using Mutation.Infrastructure;

namespace Mutation.Tests;

/// <summary>内容を読まずに file の状態を求める際に statx と .NET の API のどちらでも file の有無と長さと link の指す先を見分けられることの検査</summary>
public sealed class FileStampsFacts
{
    /// <summary>
    /// file の状態が長さを持ち同じ file では等しいこと
    /// 長さの違う書き換えで状態が変わること
    /// 消えた file では無い状態になること
    /// </summary>
    /// <param name="native">statx で求めるかどうかの指定(偽なら .NET の API だけを使用)</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_file_is_described_by_its_own_state(bool native)
    {
        using var scene = new Scene(native);
        var path = scene.Write("file.txt", "first");

        var before = scene.Of(path);
        await Assert.That(before.Length).IsEqualTo(5);
        await Assert.That(before.Modified).IsEqualTo(File.GetLastWriteTimeUtc(path));
        await Assert.That(before.LinkTarget).IsNull();
        await Assert.That(scene.Of(path)).IsEqualTo(before);
        await Assert.That(scene.OfEntry(new FileInfo(path))).IsEqualTo(before);

        scene.Write("file.txt", "longer content");
        await Assert.That(scene.Of(path).Length).IsEqualTo(14);

        File.Delete(path);
        await Assert.That(scene.Of(path)).IsEqualTo(FileStamp.Missing);
        await Assert.That(scene.OfEntry(new FileInfo(path))).IsEqualTo(FileStamp.Missing);
    }

    /// <summary>link の先の状態は指す先の file と等しく link 自身の状態は指す先を持ち指す先の内容によらないこと</summary>
    /// <param name="native">statx で求めるかどうかの指定(偽なら .NET の API だけを使用)</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_link_is_followed_or_described_itself(bool native)
    {
        using var scene = new Scene(native);
        var target = scene.Write("target.txt", "first");
        var link = File.CreateSymbolicLink(
            scene.At("link.txt"),
            File.CreateSymbolicLink(scene.At("middle.txt"), target).FullName
        ).FullName;

        await Assert.That(scene.Of(link)).IsEqualTo(scene.Of(target));
        var own = scene.OfEntry(new FileInfo(link));
        await Assert.That(own.LinkTarget).IsEqualTo(scene.At("middle.txt"));

        scene.Write("target.txt", "longer content");
        await Assert.That(scene.Of(link).Length).IsEqualTo(14);
        await Assert.That(scene.OfEntry(new FileInfo(link))).IsEqualTo(own);
    }

    /// <summary>指す先の無い link と循環する link はたどれば無い状態になり link 自身は指す先を持つこと</summary>
    /// <param name="native">statx で求めるかどうかの指定(偽なら .NET の API だけを使用)</param>
    /// <param name="target">link の指す先の名前</param>
    [Test]
    [MatrixDataSource]
    public async Task A_link_without_a_target_is_missing(
        [Matrix(true, false)] bool native,
        [Matrix("absent.txt", "link.txt")] string target
    )
    {
        using var scene = new Scene(native);
        var link = File.CreateSymbolicLink(scene.At("link.txt"), scene.At(target));

        await Assert.That(scene.Of(link.FullName)).IsEqualTo(FileStamp.Missing);
        await Assert
            .That(scene.OfEntry(new FileInfo(link.FullName)).LinkTarget)
            .IsEqualTo(scene.At(target));
    }

    /// <summary>読み取りで内容の決まらないものだけが種類を持ち link は指す先で見分けること</summary>
    /// <param name="created">置くもの(それ以外の名前はその名前を指す link)</param>
    /// <param name="kind">種類(通常の file の場合か指す先が無い場合は不在)</param>
    [Test]
    [Arguments("socket", "socket")]
    [Arguments("fifo", "fifo")]
    [Arguments("/dev/null", "device")]
    [Arguments("file.txt", null)]
    [Arguments("absent.txt", null)]
    public async Task Only_an_entry_without_fixed_content_has_a_special_kind(
        string created,
        string? kind
    )
    {
        if (!StatXStamps.Available)
        {
            return;
        }

        using var scene = new Scene(native: true);
        scene.Write("file.txt", "content");
        using var entry = SpecialFiles.Create(created, scene.At("entry"));
        var link = File.CreateSymbolicLink(scene.At("link"), scene.At("entry"));

        await Assert.That(FileStamps.SpecialKind(scene.At("entry"))).IsEqualTo(kind);
        await Assert.That(FileStamps.SpecialKind(link.FullName)).IsEqualTo(kind);
    }

    /// <summary>file を置く一時 directory と状態の求め方</summary>
    /// <param name="native">statx で求めるか</param>
    private sealed class Scene(bool native) : IDisposable
    {
        /// <summary>この環境の根</summary>
        private readonly string root = Directory
            .CreateTempSubdirectory("mutation-file-stamps-facts")
            .FullName;

        /// <summary>statx で求めるかどうかを示す値(真になるのは statx を呼べる環境だけ)</summary>
        private bool Native => native && StatXStamps.Available;

        /// <summary>指す先の file の状態</summary>
        public FileStamp Of(string path) => Native ? StatXStamps.Of(path) : PortableStamps.Of(path);

        /// <summary>file か link 自身の状態</summary>
        public FileStamp OfEntry(FileSystemInfo entry) =>
            Native ? StatXStamps.OfEntry(entry) : PortableStamps.OfEntry(entry);

        /// <summary>この環境の file の絶対 path</summary>
        public string At(string name) => Path.Combine(root, name);

        /// <summary>file の書き込み</summary>
        /// <returns>書いた file の絶対 path</returns>
        public string Write(string name, string content)
        {
            File.WriteAllText(At(name), content);
            return At(name);
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
