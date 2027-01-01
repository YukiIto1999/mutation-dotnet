using System.Collections.Concurrent;
using System.Globalization;

namespace Mutation.Application;

/// <summary>配備済みのテスト出力の隣に並べた写しの組とその置き場の占有</summary>
/// <remarks>
/// テストが自分の出力の場所から上へ辿って fixture や repository の根を探すことがある点に注意
/// 写しを別の場所に置くと変異が無くても失敗
/// 写しは配備と同じ親に置いて祖先と深さを維持
/// 変わるのは末端の名前だけ
/// 写しを作る前に占有の file に写しの名前を全て書き込んで開いている間だけ写しを使用
/// 写しを消せたときだけ file も削除
/// このため強制終了した走行と写しを消せなかった走行が残した写しのうち次の走行が占有を得て消すのは書かれた名前のものだけ
/// </remarks>
internal sealed class SwapLanes : IDisposable
{
    /// <summary>配備の directory の名前と走行ごとの識別子の間に置く印</summary>
    private const string Marker = ".mutation-";

    /// <summary>走行ごとの識別子の長さ</summary>
    private const int IdLength = 8;

    /// <summary>占有の file の拡張子</summary>
    private const string LockExtension = ".lock";

    /// <summary>写しの名前が書いてあり写しを使っている間は他の走行が開けない file</summary>
    private readonly FileStream occupancy;

    /// <summary>全ての写し</summary>
    private readonly List<SwapLane> all = [];

    /// <summary>今どの変異の実行も使っていない写し</summary>
    private readonly ConcurrentBag<SwapLane> free = [];

    /// <summary>写しの path</summary>
    private readonly string[] outputs;

    /// <summary>worker が実行の結果を書く directory を置く場所</summary>
    private readonly string results;

    /// <summary>前の走行が残した写しの除去と写しの作成</summary>
    /// <param name="testOutput">配備済みのテスト出力の directory</param>
    /// <param name="results">worker が実行の結果を書く directory を置く場所</param>
    /// <param name="count">写しの数</param>
    /// <exception cref="IOException">写しを置けない場合</exception>
    /// <exception cref="UnauthorizedAccessException">配備の隣に書けない場合</exception>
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

    /// <summary>変異の実行を始める前に全ての写しで同時に行う処理</summary>
    /// <typeparam name="T">処理の結果</typeparam>
    /// <param name="use">写しを使う処理</param>
    /// <returns>写しごとの処理の結果</returns>
    public Task<T[]> EachAsync<T>(Func<SwapLane, Task<T>> use) => Task.WhenAll(all.Select(use));

    /// <summary>空いている写し一つでの処理</summary>
    /// <typeparam name="T">処理の結果</typeparam>
    /// <param name="use">写しを使う処理</param>
    /// <returns>処理の結果</returns>
    /// <exception cref="InvalidOperationException">写しの数より多く並べて使った場合</exception>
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

    /// <summary>
    /// 写しと実行の結果と占有の除去
    /// 消せない写しについては占有の file を残して次の走行に除去を引き継ぎ
    /// </summary>
    public void Dispose()
    {
        Release(occupancy, [results, .. outputs]);
    }

    /// <summary>
    /// 前の走行が配備の隣に残した写しの除去
    /// 使用中の写しとこの道具が書いた記録でない file は除去の対象外
    /// </summary>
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
                // 使用中の写し
                // 写しの名前が走行ごとに違うため次の写しとの衝突なし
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

    /// <summary>この道具が付ける占有の file の名前かどうかの判定</summary>
    /// <param name="name">file の名前</param>
    /// <param name="beginning">走行ごとの識別子の前まで</param>
    private static bool IsRecord(string name, string beginning) =>
        Between(name, beginning, LockExtension) is { Length: IdLength } id
        && id.All(char.IsAsciiHexDigitLower);

    /// <summary>名前から前後を除いた残り(前後が違えば不在)</summary>
    private static string? Between(string name, string beginning, string ending) =>
        name.StartsWith(beginning, StringComparison.Ordinal)
        && name[beginning.Length..] is var rest
        && rest.EndsWith(ending, StringComparison.Ordinal)
            ? rest[..^ending.Length]
            : null;

    /// <summary>占有した写しの除去と除去できたときの占有の file の除去</summary>
    /// <param name="occupancy">開いている占有の file</param>
    /// <param name="outputs">占有の file に書いた写しの path</param>
    private static void Release(FileStream occupancy, IEnumerable<string> outputs)
    {
        using (occupancy)
        {
            if (outputs.Any(output => TestLeftovers.TryDiscard(output) is not null))
            {
                // 占有の file が残るので次の走行による除去
                return;
            }
        }

        File.Delete(occupancy.Name);
    }
}
