using System.Collections.Concurrent;
using System.Globalization;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の隣に並べた写しの組と、その置き場の占有</summary>
/// <remarks>
/// テストは自分の出力の場所から上へ辿って fixture や repository の根を探すことがある。写しを別の場所に置くと、変異が無くても失敗する。
/// 写しは配備と同じ親に置き、祖先と深さを保つ。変わるのは末端の名前だけである。
/// 占有の file は、写しを作る前にその名前を全て書き、開いている間だけ写しを使う。写しを消せたときだけ file も消すので、
/// 強制終了した走行と、写しを消せなかった走行の写しは、次の走行が占有を得て、書かれた名前のものだけを消す
/// </remarks>
internal sealed class SwapLanes : IDisposable
{
    /// <summary>配備の directory の名前と、走行ごとの識別子の間に置く印</summary>
    private const string Marker = ".mutation-";

    /// <summary>走行ごとの識別子の長さ</summary>
    private const int IdLength = 8;

    /// <summary>占有の file の拡張子</summary>
    private const string LockExtension = ".lock";

    /// <summary>写しを使っている間は他の走行が開けない、写しの名前を書いた file</summary>
    private readonly FileStream occupancy;

    /// <summary>全ての写し</summary>
    private readonly List<SwapLane> all = [];

    /// <summary>今どの変異の実行も使っていない写し</summary>
    private readonly ConcurrentBag<SwapLane> free = [];

    /// <summary>写しの path</summary>
    private readonly string[] outputs;

    /// <summary>worker が実行の結果を書く directory を置く場所</summary>
    private readonly string results;

    /// <summary>前の走行が残した写しの除去と、写しの作成</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="results">worker が実行の結果を書く directory を置く場所</param>
    /// <param name="count">写しの数</param>
    /// <exception cref="IOException">写しを置けない</exception>
    /// <exception cref="UnauthorizedAccessException">配備の隣に書けない</exception>
    public SwapLanes(string testOutput, string results, int count)
    {
        Sweep(testOutput);
        this.results = results;
        var prefix = testOutput + Marker + Guid.NewGuid().ToString("N")[..IdLength];
        outputs =
        [
            .. Enumerable
                .Range(0, count)
                .Select(lane => string.Create(CultureInfo.InvariantCulture, $"{prefix}-{lane}")),
        ];
        occupancy = new FileStream(
            prefix + LockExtension,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None
        );
        try
        {
            using (var record = new StreamWriter(occupancy, leaveOpen: true))
            {
                foreach (var output in outputs)
                {
                    record.WriteLine(Path.GetFileName(output));
                }
            }

            occupancy.Flush(flushToDisk: true);
            foreach (var output in outputs)
            {
                all.Add(
                    new SwapLane(
                        testOutput,
                        output,
                        Path.Combine(results, Path.GetFileName(output))
                    )
                );
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        all.ForEach(free.Add);
    }

    /// <summary>写しの数</summary>
    public int Count => all.Count;

    /// <summary>変異の実行を始める前の、全ての写しでの同時の処理</summary>
    /// <typeparam name="T">処理の結果</typeparam>
    /// <param name="use">写しを使う処理</param>
    /// <returns>写しごとの処理の結果</returns>
    public Task<T[]> EachAsync<T>(Func<SwapLane, Task<T>> use) => Task.WhenAll(all.Select(use));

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

    /// <summary>写しと実行の結果と占有の除去。消せない写しは、占有の file を残して次の走行に任せる</summary>
    public void Dispose()
    {
        Release(occupancy, [results, .. outputs]);
    }

    /// <summary>前の走行が配備の隣に残した写しの除去。使用中の写しと、この道具が書いた記録でない file は残す</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    private static void Sweep(string testOutput)
    {
        var beside = Path.GetDirectoryName(testOutput)!;
        foreach (
            var file in Directory
                .GetFiles(beside)
                .Where(file =>
                    IsRecord(Path.GetFileName(file), Path.GetFileName(testOutput) + Marker)
                )
        )
        {
            FileStream abandoned;
            try
            {
                abandoned = new FileStream(
                    file,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None
                );
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // 使用中の写しである。写しの名前は走行ごとに違うので、次の写しとぶつからない
                continue;
            }

            using var record = new StreamReader(abandoned);
            var names = record
                .ReadToEnd()
                .Split(
                    '\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                );
            var lane = Path.GetFileNameWithoutExtension(file) + "-";
            if (
                names.All(name =>
                    Between(name, lane, "") is { Length: > 0 } number
                    && number.All(char.IsAsciiDigit)
                )
            )
            {
                Release(abandoned, names.Select(name => Path.Combine(beside, name)));
            }
        }
    }

    /// <summary>この道具が付ける、占有の file の名前か</summary>
    /// <param name="name">file の名前</param>
    /// <param name="beginning">走行ごとの識別子の前まで</param>
    private static bool IsRecord(string name, string beginning) =>
        Between(name, beginning, LockExtension) is { Length: IdLength } id
        && id.All(char.IsAsciiHexDigitLower);

    /// <summary>名前から前後を除いた残り。前後が違えば不在</summary>
    private static string? Between(string name, string beginning, string ending) =>
        name.StartsWith(beginning, StringComparison.Ordinal)
        && name[beginning.Length..] is var rest
        && rest.EndsWith(ending, StringComparison.Ordinal)
            ? rest[..^ending.Length]
            : null;

    /// <summary>占有した写しの除去と、除去できたときの占有の file の除去</summary>
    /// <param name="occupancy">開いている占有の file</param>
    /// <param name="outputs">占有の file に書いた写しの path</param>
    private static void Release(FileStream occupancy, IEnumerable<string> outputs)
    {
        using (occupancy)
        {
            if (outputs.Any(output => TestLeftovers.TryDiscard(output) is not null))
            {
                // 占有の file が残るので、次の走行が消す
                return;
            }
        }

        File.Delete(occupancy.Name);
    }
}
