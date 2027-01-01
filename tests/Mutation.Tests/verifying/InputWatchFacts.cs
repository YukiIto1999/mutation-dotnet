using Mutation.Application;
using Mutation.Infrastructure;

namespace Mutation.Tests;

/// <summary>捕捉した入力を更新日時でなく内容で照合することと配備済みの file と build の入力の範囲の検査</summary>
public sealed class InputWatchFacts
{
    /// <summary>
    /// 内容を書き換えた配備済みの file はどちらの範囲でも置き換わった入力になること
    /// source と project file は全体の範囲でだけ置き換わった入力になること
    /// </summary>
    /// <param name="name">書き換える file</param>
    /// <param name="deployed">配備済みの範囲でも置き換わりになるか</param>
    [Test]
    [Arguments("bin/Tests.dll", true)]
    [Arguments("bin/Tests.deps.json", true)]
    [Arguments("bin/Tests.runtimeconfig.json", true)]
    [Arguments("bin/Target.dll", true)]
    [Arguments("bin/ja/Library.resources.dll", true)]
    [Arguments("bin/runtimes/linux-x64/native/libnative.so", true)]
    [Arguments("src/Target.cs", false)]
    [Arguments("src/Target.csproj", false)]
    [Arguments("src/Upstream.cs", false)]
    [Arguments("src/Reference.dll", false)]
    public async Task Rewriting_an_input_is_reported_in_the_scopes_that_read_it(
        string name,
        bool deployed
    )
    {
        using var scene = new InputWatchScene();
        var watch = scene.Capture();

        scene.Write(name, "REPLACED");

        await Assert.That(watch.Changed(InputScope.Everything)).IsEquivalentTo([scene.At(name)]);
        await Assert
            .That(watch.Changed(InputScope.Deployed))
            .IsEquivalentTo(deployed ? [scene.At(name)] : Array.Empty<string>());
    }

    /// <summary>同じ長さの別の内容も置き換わりになり更新日時だけの変化と元の内容へ戻した書き直しは置き換わりにならないこと</summary>
    [Test]
    public async Task The_content_decides_and_not_the_time_stamp()
    {
        using var scene = new InputWatchScene();
        var watch = scene.Capture();
        var original = await File.ReadAllTextAsync(scene.At("src/Target.cs"));

        File.SetLastWriteTimeUtc(scene.At("src/Target.cs"), DateTime.UtcNow.AddHours(1));
        await Assert.That(watch.Changed(InputScope.Everything)).IsEmpty();

        scene.Write("src/Target.cs", new string('x', original.Length));
        File.SetLastWriteTimeUtc(scene.At("src/Target.cs"), DateTime.UtcNow.AddHours(2));
        await Assert
            .That(watch.Changed(InputScope.Everything))
            .IsEquivalentTo([scene.At("src/Target.cs")]);

        scene.Write("src/Target.cs", original);
        await Assert.That(watch.Changed(InputScope.Everything)).IsEmpty();
    }

    /// <summary>同じ長さの内容へ書き換えて更新日時を戻した入力も更新日時の同じ別の file へ付け替えた link も置き換わりになること</summary>
    /// <param name="link">入力が symbolic link か</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_replacement_that_restores_the_time_stamp_is_reported(bool link)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var scene = new InputWatchScene();
        var (source, time) = (
            scene.At("src/Target.cs"),
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        );
        foreach (
            var (name, content) in new[] { ("src/first.txt", "first"), ("src/other.txt", "other") }
        )
        {
            scene.Write(name, content);
            File.SetLastWriteTimeUtc(scene.At(name), time);
        }

        File.Delete(source);
        if (link)
        {
            File.CreateSymbolicLink(source, scene.At("src/first.txt"));
        }
        else
        {
            File.Copy(scene.At("src/first.txt"), source);
        }

        var watch = scene.Capture();
        if (link)
        {
            File.Delete(source);
            File.CreateSymbolicLink(source, scene.At("src/other.txt"));
        }
        else
        {
            await File.WriteAllTextAsync(source, "other");
            File.SetLastWriteTimeUtc(source, time);
        }

        await Assert.That(watch.Changed(InputScope.Everything)).IsEquivalentTo([source]);
    }

    /// <summary>消えた入力も置き換わりになり捕捉したときに無かった入力が現れても置き換わりになること</summary>
    [Test]
    public async Task A_removed_input_and_an_input_that_appears_are_reported()
    {
        using var scene = new InputWatchScene();
        File.Delete(scene.At("src/Upstream.cs"));
        var watch = scene.Capture();

        File.Delete(scene.At("bin/Target.dll"));
        scene.Write("src/Upstream.cs", "class Upstream;");

        await Assert
            .That(watch.Changed(InputScope.Everything))
            .IsEquivalentTo([scene.At("bin/Target.dll"), scene.At("src/Upstream.cs")]);
    }

    /// <summary>
    /// 内容の hash は見張る file なら捕捉したときの内容を使い見張らない file なら今の内容を使って求めること
    /// 読めない file ではその path を返すこと
    /// </summary>
    /// <param name="name">捕捉の後に書き換える file</param>
    /// <param name="captured">捕捉したときの内容の hash になるか</param>
    [Test]
    [Arguments("bin/Target.dll", true)]
    [Arguments("src/Target.cs", true)]
    [Arguments("bin/data.json", false)]
    public async Task The_hash_of_a_watched_file_stays_the_captured_one(string name, bool captured)
    {
        using var scene = new InputWatchScene();
        var before = InputClosure.HashOf(scene.At(name)).Verified();
        var hashes = scene.Capture().Hashes();

        scene.Write(name, "REPLACED");

        await Assert
            .That(hashes(scene.At(name)).Verified())
            .IsEqualTo(captured ? before : InputClosure.HashOf(scene.At(name)).Verified());
        await Assert.That(InputClosure.HashOf(scene.At(name)).Verified()).IsNotEqualTo(before);
        await Assert
            .That(hashes(scene.At("src/absent.cs")).UnverifiedPath())
            .IsEqualTo(scene.At("src/absent.cs"));
    }

    /// <summary>deps.json が挙げない配備先の file はテストが書いても置き換わりにならないこと</summary>
    [Test]
    public async Task Files_the_tests_write_next_to_the_assembly_are_not_inputs()
    {
        using var scene = new InputWatchScene();
        var watch = scene.Capture();

        scene.Write("bin/output.log", "written by a test");
        scene.Write("bin/data.json", "rewritten by a test");

        await Assert.That(watch.Changed(InputScope.Everything)).IsEmpty();
    }

    /// <summary>deps.json を読めない配備でもテスト assembly とその設定は見張ること</summary>
    /// <param name="deps">deps.json の内容(不在なら file なし)</param>
    [Test]
    [Arguments(null)]
    [Arguments("{ torn")]
    [Arguments("{}")]
    public async Task Without_a_readable_dependency_list_the_test_assembly_is_still_watched(
        string? deps
    )
    {
        using var scene = new InputWatchScene();
        File.Delete(scene.At("bin/Tests.deps.json"));
        if (deps is not null)
        {
            scene.Write("bin/Tests.deps.json", deps);
        }

        var watch = scene.Capture();
        scene.Write("bin/Target.dll", "REPLACED");
        scene.Write("bin/Tests.dll", "REPLACED");

        await Assert
            .That(watch.Changed(InputScope.Deployed))
            .IsEquivalentTo([scene.At("bin/Tests.dll")]);
    }
}
