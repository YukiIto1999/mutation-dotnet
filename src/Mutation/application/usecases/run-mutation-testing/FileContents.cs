using System.Buffers;

namespace Mutation.Application;

/// <summary>二つの file の内容の照合</summary>
internal static class FileContents
{
    /// <summary>一度に読む長さ</summary>
    private const int ReadBytes = 128 * 1024;

    /// <summary>両方の file を最後まで読んで同じ内容と確かめられたかの判定</summary>
    /// <param name="left">照合する file の path</param>
    /// <param name="right">もう一方の file の path</param>
    /// <returns>同じ内容なら真(どちらかが無いか読めなければ偽)</returns>
    public static bool Same(string left, string right)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(2 * ReadBytes);
        try
        {
            using var a = Open(left);
            using var b = Open(right);
            if (a.Length != b.Length)
            {
                return false;
            }

            var x = buffer.AsSpan(0, ReadBytes);
            var y = buffer.AsSpan(ReadBytes, ReadBytes);
            while (true)
            {
                var read = a.ReadAtLeast(x, x.Length, throwOnEndOfStream: false);
                if (
                    read != b.ReadAtLeast(y, y.Length, throwOnEndOfStream: false)
                    || !x[..read].SequenceEqual(y[..read])
                )
                {
                    return false;
                }

                if (read < x.Length)
                {
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>読む長さを自分で決めるので FileStream の buffer を持たない読み取り</summary>
    private static FileStream Open(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 0,
            FileOptions.SequentialScan
        );
}
