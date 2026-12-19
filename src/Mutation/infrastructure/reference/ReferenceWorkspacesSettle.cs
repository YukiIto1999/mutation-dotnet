using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceWorkspaces
{
    /// <inheritdoc />
    public WorkspaceMark Mark(ReferenceLayout layout)
    {
        var files = new Dictionary<string, (long, DateTime)>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Entries(layout))
        {
            if (entry is FileInfo file)
            {
                files[file.FullName] = (file.Length, file.LastWriteTimeUtc);
            }
            else
            {
                directories.Add(entry.FullName);
            }
        }

        return new WorkspaceMark(files, directories);
    }

    /// <inheritdoc />
    public ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark)
    {
        try
        {
            var entries = Entries(layout).ToArray();
            var files = entries.OfType<FileInfo>().ToArray();
            if (files.Count(file => mark.Files.ContainsKey(file.FullName)) != mark.Files.Count)
            {
                return new ReferenceFailure("settle", "テストの実行が作業領域の file を消した");
            }

            if (files.FirstOrDefault(file => mark.Files.TryGetValue(file.FullName, out var before) && before != (file.Length, file.LastWriteTimeUtc))
                is { } changed)
            {
                return new ReferenceFailure("settle", $"テストの実行が作業領域の {changed.FullName} を書き換えた");
            }

            // 足された directory は中身ごと消す。個別に消すのは、元からあった directory の直下に足された file と directory だけ
            var added = entries.Where(entry => entry is FileInfo ? !mark.Files.ContainsKey(entry.FullName) : !mark.Directories.Contains(entry.FullName));
            foreach (var entry in added.Where(entry => Kept(layout, mark, Path.GetDirectoryName(entry.FullName)!)))
            {
                if (entry is DirectoryInfo directory)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }

            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ReferenceFailure("settle", error.Message);
        }
    }

    /// <summary>実行の前からあった directory か</summary>
    private static bool Kept(ReferenceLayout layout, WorkspaceMark mark, string directory) =>
        directory == layout.Workspace || mark.Directories.Contains(directory);

    /// <summary>作業領域の全ての file と directory。隠し file を含み、directory の symbolic link はたどらない</summary>
    private static IEnumerable<FileSystemInfo> Entries(ReferenceLayout layout) =>
        new DirectoryInfo(layout.Workspace).EnumerateFileSystemInfos(
            "*",
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }
        );
}
