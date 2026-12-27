using Mutation.Domain;
using Mutation.Infrastructure;

namespace Mutation.Tests;

/// <summary>配備済みのテストと、対象と参照先の project を置いた一時 directory</summary>
internal sealed class InputWatchScene : IDisposable
{
    /// <summary>この環境の根</summary>
    private readonly string root = Directory
        .CreateTempSubdirectory("mutation-input-watch-facts")
        .FullName;

    /// <summary>配備と source を書いた環境の作成</summary>
    public InputWatchScene()
    {
        foreach (
            var name in new[]
            {
                "bin/Tests.dll",
                "bin/Tests.runtimeconfig.json",
                "bin/Target.dll",
                "bin/ja/Library.resources.dll",
                "bin/runtimes/linux-x64/native/libnative.so",
                "bin/data.json",
                "src/Target.cs",
                "src/Target.csproj",
                "src/Tests.csproj",
                "src/Upstream.csproj",
                "src/Upstream.cs",
                "src/Reference.dll",
            }
        )
        {
            Write(name, $"original of {name}");
        }

        Write(
            "bin/Tests.deps.json",
            """
            {"targets":{".NETCoreApp,Version=v10.0":{
              "Tests/1.0.0":{"dependencies":{"Target":"1.0.0"},"runtime":{"Tests.dll":{}}},
              "Target/1.0.0":{"runtime":{"Target.dll":{}}},
              "Library/2.0.0":{"resources":{"lib/net10.0/ja/Library.resources.dll":{"locale":"ja"}},
                "runtimeTargets":{"runtimes/linux-x64/native/libnative.so":{"rid":"linux-x64","assetType":"native"}}}}}}
            """
        );
    }

    /// <summary>この環境の file の絶対 path</summary>
    /// <param name="name">根からの相対 path</param>
    public string At(string name) => Path.Combine(root, name);

    /// <summary>file の書き込み</summary>
    /// <param name="name">根からの相対 path</param>
    /// <param name="content">内容</param>
    public void Write(string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), content);
    }

    /// <summary>今の内容を基準にした見張り</summary>
    public InputWatch Capture() =>
        InputWatch.Capture(
            new TargetGraph(
                new ProjectInputs(
                    At("src/Target.csproj"),
                    [At("src/Target.cs")],
                    [At("src/Reference.dll")]
                ),
                new ProjectInputs(At("src/Tests.csproj"), [], []),
                [new ProjectInputs(At("src/Upstream.csproj"), [At("src/Upstream.cs")], [])],
                []
            ),
            At("bin/Tests.dll")
        );

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(root, recursive: true);
}
