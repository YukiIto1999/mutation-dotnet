using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>root の外の祖先 directory から build が暗黙に読む設定の照合の検査</summary>
public sealed class AncestorInputsFacts
{
    /// <summary>root の祖先と作業 directory の祖先から読む設定が違えば違う file だけを挙げて拒むこと</summary>
    /// <param name="scratchParent">一時 directory の下にあり作業 directory を置く directory</param>
    /// <param name="differing">挙げる file の一時 directory からの相対 path(一致すれば空)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("a", "")]
    [Arguments("b", "a/Directory.Build.props, b/global.json")]
    public async Task Differing_ancestor_build_inputs_are_listed(
        string scratchParent,
        string differing
    )
    {
        using var tree = new Tree();
        tree.Write("Directory.Packages.props", "<Project />");
        tree.Write("a/Directory.Build.props", "<Project />");
        tree.Write("b/global.json", "{}");

        await Assert.That(tree.Mismatch(scratchParent, "a/root")).IsEqualTo(differing);
    }

    /// <summary>root に置いた設定で探索が終わるときだけその外側にある同じ名前の設定を比べないこと</summary>
    /// <param name="name">外側と root の両方に置く設定の名前</param>
    /// <param name="inner">root に置く設定の内容</param>
    /// <param name="ends">探索が root の中で終わるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("Directory.Build.props", "<Project />", true)]
    [Arguments(
        "Directory.Build.props",
        "<Project><Import Project=\"../shared/Common.props\" /></Project>",
        true
    )]
    [Arguments(
        "Directory.Build.props",
        "<Project><Import Project=\"../Directory.Build.props\" /></Project>",
        false
    )]
    [Arguments(
        "Directory.Build.targets",
        "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('$(Name)', '../'))\" /></Project>",
        false
    )]
    [Arguments(
        "Directory.Packages.props",
        "<Project><Import Project=\"../$(MSBuildThisFile)\" /></Project>",
        false
    )]
    [Arguments("Directory.Solution.props", "<Project />", true)]
    [Arguments(
        "Directory.Solution.props",
        "<Project><Import Project=\"../Directory.Solution.props\" /></Project>",
        false
    )]
    [Arguments("Directory.Solution.targets", "<Project />", true)]
    [Arguments(
        "Directory.Solution.targets",
        "<Project><Import Project=\"../Directory.Solution.targets\" /></Project>",
        false
    )]
    [Arguments("Directory.Build.rsp", "-nologo", true)]
    [Arguments("Directory.Build.rsp", "@../Directory.Build.rsp", false)]
    [Arguments("global.json", "{}", true)]
    [Arguments("nuget.config", "<configuration />", false)]
    [Arguments(".globalconfig", "is_global = true", false)]
    [Arguments(".editorconfig", "# 最上位\nRoot = TRUE\n\n[*]\nindent_size = 4", true)]
    [Arguments(".editorconfig", "root = false\n[*]\nindent_size = 4", false)]
    [Arguments(".editorconfig", "[*]\nroot = true", false)]
    public async Task A_setting_in_the_root_hides_the_outer_one_only_when_it_ends_the_search(
        string name,
        string inner,
        bool ends
    )
    {
        using var tree = new Tree();
        tree.Write($"a/{name}", "");
        tree.Write($"a/root/{name}", inner);

        await Assert.That(tree.Mismatch("b", "a/root")).IsEqualTo(ends ? "" : $"a/{name}");
    }

    /// <summary>並んだ root はそれぞれの祖先を作業 directory の祖先と比べること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Every_root_is_compared_with_the_scratch_directory_on_its_own()
    {
        using var tree = new Tree();
        tree.Write("a/global.json", "{}");
        tree.Write("a/root/File.cs", "");
        tree.Write("b/root/File.cs", "");

        await Assert.That(tree.Mismatch("a", "a/root", "b/root")).IsEqualTo("a/global.json");
        await Assert.That(tree.Mismatch("b", "b/root")).IsEqualTo("");
    }

    /// <summary>作業 directory の祖先のうちまだ無い directory は設定を持たないものとして比べること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Ancestors_that_do_not_exist_yet_hold_no_setting()
    {
        using var tree = new Tree();
        tree.Write("a/root/File.cs", "");
        tree.Write("b/global.json", "{}");

        await Assert
            .That(tree.Mismatch(Path.Combine("b", "absent", "deep"), "a/root"))
            .IsEqualTo("b/global.json");
    }

    /// <summary>root の設定を読めず外側を取り込むか決められなければ例外で終わらずその file を挙げて拒むこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_unreadable_setting_in_the_root_is_reported()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var tree = new Tree();
        var inner = tree.Write("a/root/Directory.Build.props", "<Project />");
        File.SetUnixFileMode(inner, UnixFileMode.None);

        await Assert.That(tree.Mismatch("b", "a/root")).Contains("a/root/Directory.Build.props");
    }

    /// <summary>root と作業 directory の親を置く一時 directory</summary>
    private sealed class Tree : IDisposable
    {
        /// <summary>一時 directory</summary>
        private readonly string top = Directory.CreateTempSubdirectory("ancestor-inputs").FullName;

        /// <summary>file の書き込み(親の directory も作成)</summary>
        /// <returns>書いた file の絶対 path</returns>
        public string Write(string relative, string text)
        {
            var path = Path.Combine(top, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>食い違いとして挙げられた file ごとに一時 directory からの相対 path を並べたもの(一致すれば空)</summary>
        /// <param name="scratchParent">作業 directory の親</param>
        /// <param name="roots">写す root</param>
        public string Mismatch(string scratchParent, params string[] roots)
        {
            var mismatch = AncestorInputs.Mismatch(
                [.. roots.Select(root => Path.Combine(top, root))],
                Path.Combine(top, scratchParent, "scratch")
            );
            return mismatch is null
                ? ""
                : mismatch
                    .Detail[(mismatch.Detail.IndexOf(": ", StringComparison.Ordinal) + 2)..]
                    .Replace(top + Path.DirectorySeparatorChar, "", StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public void Dispose() => Directory.Delete(top, recursive: true);
    }
}
