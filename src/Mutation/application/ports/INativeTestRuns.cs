using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>build したテストをテスト基盤の通常の起動で新規 process として実行する port</summary>
public interface INativeTestRuns
{
    /// <summary>テストの実行一回</summary>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="uids">実行するテストの識別子(空なら全件)</param>
    /// <param name="resultsDirectory">テスト基盤が結果 file を書く directory</param>
    /// <param name="publishedDirectory">
    /// VSTest の TRX の公開先(未指定時は実行先に全件を保存)
    /// MTP の server mode の実行は結果 file を書かないので公開先は不使用
    /// </param>
    /// <param name="limits">process を止める上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の観測</returns>
    Task<NativeTestRun> RunAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids,
        string resultsDirectory,
        string? publishedDirectory,
        RunLimits limits,
        CancellationToken cancellation
    );

    /// <summary>識別子を指定した実行で結果に記録されるべきテストの識別子の導出</summary>
    /// <remarks>MTP の server mode の結果に記録するのは UID そのもの</remarks>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="uids">テスト基盤に渡すテストの識別子</param>
    /// <returns>記録される識別子から入力 UID の位置への一対一対応か対応を証明できない失敗</returns>
    Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    );

    /// <summary>worker が観測した元の名簿の識別子と全件実行の結果に記録される識別子の対応の導出</summary>
    /// <remarks>
    /// MTP の起動は <see cref="ExpectedTestIds"/> と同じ導出
    /// VSTest の起動での導出は次の両方を満たす場合に限定
    /// worker による xunit v2 の UID の観測
    /// その UID から testId への導出を source で確認した adapter の配備
    /// </remarks>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="uids">worker が観測したテストの識別子</param>
    /// <returns>
    /// 記録される識別子から入力 UID の位置への一対一対応か対応を証明できない失敗
    /// 導出を確認していない起動では不在
    /// </returns>
    Result<Dictionary<string, int>, ReferenceFailure>? RosterTestIds(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids
    );
}
