using Mutation.Infrastructure.Dotnet;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>他の利用者に読ませない directory の作成の検査</summary>
public sealed class OwnerOnlyDirectoryFacts
{
    /// <summary>Linux と macOS では、作った directory を利用者だけが開けること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_the_owner_can_open_the_created_directory()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var parent = Directory.CreateTempSubdirectory("owner-only");
        try
        {
            var path = Path.Combine(parent.FullName, "created");

            OwnerOnlyDirectory.Create(path);

            await Assert
                .That(File.GetUnixFileMode(path))
                .IsEqualTo(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                );
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }
}
