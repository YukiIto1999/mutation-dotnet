using Mutation.Infrastructure.Dotnet;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>検査器を起動する共有 framework の設定の選択の検査</summary>
public sealed class RuntimeConfigsFacts
{
    /// <summary>読み込む側の設定が 自身より新しい major の基本の framework を求めるときだけ それが選ばれること</summary>
    /// <param name="loaded">読み込む側の設定の中身</param>
    /// <param name="expected">選ばれる設定の file 名</param>
    [Test]
    [Arguments(
        """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}""",
        "loaded.json"
    )]
    [Arguments(
        """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"11.0.0-rc.2.25502.107"}}}""",
        "loaded.json"
    )]
    [Arguments(
        """{"runtimeOptions":{"frameworks":[{"name":"Microsoft.AspNetCore.App","version":"12.0.0"},{"name":"Microsoft.NETCore.App","version":"11.0.1"}]}}""",
        "loaded.json"
    )]
    [Arguments(
        """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.9"}}}""",
        "own.json"
    )]
    [Arguments(
        """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"9.0.0"}}}""",
        "own.json"
    )]
    [Arguments(
        """{"runtimeOptions":{"frameworks":[{"name":"Microsoft.AspNetCore.App","version":"12.0.0"}]}}""",
        "own.json"
    )]
    [Arguments(
        """{"runtimeOptions":{/* 利用者の注釈 */"framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}""",
        "loaded.json"
    )]
    [Arguments(
        """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"},}}""",
        "own.json"
    )]
    [Arguments("""{"runtimeOptions":{}}""", "own.json")]
    [Arguments("not json", "own.json")]
    [Arguments(null, "own.json")]
    public async Task The_config_of_the_loaded_assembly_wins_only_for_a_newer_major(
        string? loaded,
        string expected
    )
    {
        var directory = Directory.CreateTempSubdirectory("mutation-runtime-config").FullName;
        try
        {
            var own = Path.Combine(directory, "own.json");
            var other = Path.Combine(directory, "loaded.json");
            await File.WriteAllTextAsync(
                own,
                """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}"""
            );
            if (loaded is not null)
            {
                await File.WriteAllTextAsync(other, loaded);
            }

            await Assert
                .That(Path.GetFileName(RuntimeConfigs.Newer(own, other)))
                .IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
