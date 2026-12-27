using System.IO.Enumeration;
using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceWorkspaces
{
    /// <inheritdoc />
    public WorkspaceMark Mark(ReferenceLayout layout)
    {
        var files = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Entries(layout))
        {
            if (IsPlainDirectory(entry))
            {
                directories.Add(entry.FullName);
            }
            else
            {
                files[entry.FullName] = FileStamps.OfEntry(entry);
            }
        }

        return new WorkspaceMark(files, directories);
    }

    /// <inheritdoc />
    public ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark)
    {
        try
        {
            var entries = Entries(layout, mark.Directories).ToArray();
            var files = entries.Where(entry => !IsPlainDirectory(entry)).ToArray();
            if (files.Count(file => mark.Files.ContainsKey(file.FullName)) != mark.Files.Count)
            {
                return new ReferenceFailure("settle", "テストの実行が作業領域の file を消した");
            }

            if (
                files.FirstOrDefault(file =>
                    mark.Files.TryGetValue(file.FullName, out var before)
                    && before != FileStamps.OfEntry(file)
                ) is
                { } changed
            )
            {
                return new ReferenceFailure(
                    "settle",
                    $"テストの実行が作業領域の {changed.FullName} を書き換えた"
                );
            }

            foreach (
                var added in entries.Where(entry =>
                    IsPlainDirectory(entry)
                        ? !mark.Directories.Contains(entry.FullName)
                        : !mark.Files.ContainsKey(entry.FullName)
                )
            )
            {
                TestLeftovers.Discard(added);
            }

            // file は一つも消えていないので、消えた directory は中身を持っていなかった
            foreach (
                var removed in mark.Directories.Except(
                    entries.Where(IsPlainDirectory).Select(directory => directory.FullName)
                )
            )
            {
                Directory.CreateDirectory(removed);
            }

            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new ReferenceFailure("settle", error.Message);
        }
    }

    /// <summary>link でない directory か。directory を指す link は、指す先でなく link 自身の状態を見る</summary>
    private static bool IsPlainDirectory(FileSystemInfo entry) =>
        (entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint))
        == FileAttributes.Directory;

    /// <summary>作業領域の file と directory。隠し file を含み、directory の symbolic link はたどらない</summary>
    /// <param name="layout">作業領域の配置</param>
    /// <param name="known">中を調べる directory の絶対 path の集合。不在なら全て調べる。テストが足した directory は権限を外されていることがあり、中を調べずに丸ごと消す</param>
    private static FileSystemEnumerable<FileSystemInfo> Entries(
        ReferenceLayout layout,
        IReadOnlySet<string>? known = null
    ) =>
        new(
            layout.Workspace,
            static (ref entry) => entry.ToFileSystemInfo(),
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = 0,
                IgnoreInaccessible = false,
            }
        )
        {
            ShouldRecursePredicate = (ref entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0
                && known?.Contains(entry.ToFullPath()) != false,
        };
}
