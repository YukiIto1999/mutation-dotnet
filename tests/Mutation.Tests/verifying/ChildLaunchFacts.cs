using Mutation.Infrastructure.Processes;
using TUnit.Assertions.Enums;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>子 process の起動情報の組み立ての検査</summary>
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
}
