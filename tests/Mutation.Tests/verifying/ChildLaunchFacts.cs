using Mutation.Infrastructure.Processes;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process の起動情報の組み立てと、起動に使う監視の探索の検査</summary>
public sealed class ChildLaunchFacts
{
    /// <summary>監視を挟めない platform では、指定の実行 file を直接起動し、残りだけを順に引数で渡すこと</summary>
    [Test]
    public async Task Without_a_supervisor_the_command_itself_is_started_with_the_rest_as_arguments()
    {
        var start = ChildLaunch.StartInfo(
            ["dotnet", "build", "A.csproj"],
            Path.GetTempPath(),
            environmentEntry: null,
            exitFile: null
        );

        await Assert.That(start.FileName).IsEqualTo("dotnet");
        await Assert
            .That(start.ArgumentList)
            .IsEquivalentTo(["build", "A.csproj"], CollectionOrdering.Matching);
    }

    /// <summary>PATH の相対の directory にある同名の file は使わず、後に続く絶対の directory から選ぶこと</summary>
    [Test]
    public async Task The_supervisor_is_never_taken_from_a_relative_search_directory()
    {
        var directory = Directory.CreateTempSubdirectory("mutation-tests-").FullName;
        try
        {
            var expected = Path.Combine(directory, "setsid");
            await File.WriteAllTextAsync(expected, "");
            var relative = Path.GetRelativePath(Environment.CurrentDirectory, directory);

            var found = LinuxChildProcess.FindSetsid(
                string.Join(Path.PathSeparator, relative, directory)
            );

            await Assert.That(found).IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
