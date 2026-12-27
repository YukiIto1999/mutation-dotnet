using System.Buffers;
using System.Xml.Linq;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>framework を指定した走行の build の入口の検査</summary>
public sealed class BuildEntriesFacts
{
    /// <summary>MSBuild の item で escape しなければならない文字のうち、% 以外</summary>
    private static readonly SearchValues<char> Special = SearchValues.Create("$@';*?");

    /// <summary>MSBuild の item で意味を持つ文字を含むテスト project の path を、MSBuild が元の path へ戻せる形で入口に書くこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Test_project_paths_with_msbuild_special_characters_reach_the_build_literally()
    {
        var directory = Directory.CreateTempSubdirectory("build-entries").FullName;
        try
        {
            var whole = Path.Combine(directory, "a%24b$c@d'e;f*g?h", "Whole.Tests.csproj");
            var framed = Path.Combine(directory, "x;y", "Framed.Tests.csproj");
            var project = Path.Combine(directory, "Target.csproj");

            var entry = await BuildEntries.WriteAsync(
                [
                    new TargetProjects(project, whole, "Debug"),
                    new TargetProjects(project, framed, "Debug", "net10.0"),
                ],
                directory
            );

            string[] included =
            [
                .. XDocument
                    .Load(entry)
                    .Descendants()
                    .Where(element => element.Name.LocalName is "RestoreProject" or "BuildProject")
                    .Select(element => element.Attribute("Include")!.Value),
            ];
            await Assert
                .That(included.Select(Uri.UnescapeDataString).ToArray())
                .IsEquivalentTo([whole, framed, whole, framed]);
            await Assert
                .That(included.Any(include => include.AsSpan().ContainsAny(Special)))
                .IsFalse();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
