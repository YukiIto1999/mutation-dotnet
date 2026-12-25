using System.Collections.Concurrent;
using System.Globalization;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の隣に並べた写しの組と、その置き場の占有</summary>
/// <remarks>
/// テストは自分の出力の場所から上へ辿って fixture や repository の根を探すことがある。写しを別の場所に置くと、変異が無くても失敗する。
/// 写しは配備と同じ親に置き、祖先と深さを保つ。変わるのは末端の名前だけである。
/// 占有の file を開いている間だけ写しを使う。強制終了した走行の写しは、占有を得られることで見分けて次の走行が消す
/// </remarks>
internal sealed class SwapLanes : IDisposable
{
    /// <summary>配備の directory の名前と、走行ごとの識別子の間に置く印</summary>
    private const string Marker = ".mutation-";

    /// <summary>占有の file の拡張子</summary>
    private const string LockExtension = ".lock";

    /// <summary>写しが使われていないことの表明。閉じると file も消える</summary>
    private readonly FileStream occupancy;

    /// <summary>走行の識別子までの、写しの path の先頭</summary>
    private readonly string prefix;

    /// <summary>worker が実行の結果を書く directory を置く場所</summary>
    private readonly string results;

    /// <summary>今どの実行も使っていない写し</summary>
    private readonly ConcurrentBag<SwapLane> free = [];

    /// <summary>強制終了した走行が残した写しの除去と、写しの作成</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="results">worker が実行の結果を書く directory を置く場所</param>
    /// <param name="count">写しの数</param>
    /// <exception cref="IOException">写しを置けない</exception>
    /// <exception cref="UnauthorizedAccessException">配備の隣に書けない</exception>
    public SwapLanes(string testOutput, string results, int count)
    {
        Sweep(testOutput);
        this.results = results;
        Count = count;
        prefix = testOutput + Marker + Guid.NewGuid().ToString("N")[..8];
        occupancy = new FileStream(prefix + LockExtension, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            for (var lane = 0; lane < count; lane++)
            {
                var name = lane.ToString(CultureInfo.InvariantCulture);
                free.Add(new SwapLane(testOutput, $"{prefix}-{name}", Path.Combine(results, name)));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>写しの数</summary>
    public int Count { get; }

    /// <summary>空いている写し一つでの処理</summary>
    /// <typeparam name="T">処理の結果</typeparam>
    /// <param name="use">写しを使う処理</param>
    /// <returns>処理の結果</returns>
    /// <exception cref="InvalidOperationException">写しの数より多く並べて使った</exception>
    public async Task<T> UseAsync<T>(Func<SwapLane, Task<T>> use)
    {
        if (!free.TryTake(out var lane))
        {
            throw new InvalidOperationException("空いている写しが無い");
        }

        try
        {
            return await use(lane).ConfigureAwait(false);
        }
        finally
        {
            free.Add(lane);
        }
    }

    /// <summary>写しと実行の結果と占有の除去</summary>
    public void Dispose()
    {
        try
        {
            Remove(prefix);
            if (Directory.Exists(results))
            {
                Directory.Delete(results, recursive: true);
            }
        }
        finally
        {
            occupancy.Dispose();
        }
    }

    /// <summary>強制終了した走行が配備の隣に残した写しの除去。使用中の写しと、消せない写しは残す</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    private static void Sweep(string testOutput)
    {
        var beginning = Path.GetFileName(testOutput) + Marker;
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(testOutput)!)
            .Where(file => Path.GetFileName(file).StartsWith(beginning, StringComparison.Ordinal) && Path.GetExtension(file) == LockExtension))
        {
            try
            {
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Remove(Path.ChangeExtension(file, null));
                }

                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 使用中の写しか、テストが権限を外した写しである。写しの名前は走行ごとに違うので、残っても次の写しとぶつからない
            }
        }
    }

    /// <summary>一つの走行が作った全ての写しの除去</summary>
    /// <param name="prefix">走行の識別子までの、写しの path の先頭</param>
    private static void Remove(string prefix)
    {
        foreach (var lane in Directory.GetDirectories(Path.GetDirectoryName(prefix)!)
            .Where(directory => Path.GetFileName(directory).StartsWith(Path.GetFileName(prefix) + "-", StringComparison.Ordinal)))
        {
            Directory.Delete(lane, recursive: true);
        }
    }
}
