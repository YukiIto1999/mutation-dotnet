using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>build したテストを、テスト基盤の通常の起動で新規 process として実行する port</summary>
public interface INativeTestRuns
{
    /// <summary>テストの実行一回</summary>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="uids">実行するテストの識別子。空なら全件</param>
    /// <param name="resultsDirectory">テスト基盤が結果 file を書く directory</param>
    /// <param name="publishedDirectory">TRX の公開先。未指定時は実行先に全件を保存</param>
    /// <param name="timeout">process の期限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>実行の観測</returns>
    Task<NativeTestRun> RunAsync(
        NativeTestLaunch launch,
        IReadOnlyList<string> uids,
        string resultsDirectory,
        string? publishedDirectory,
        TimeSpan timeout,
        CancellationToken cancellation
    );

    /// <summary>識別子を指定した実行で、結果 file に記録されるべきテストの識別子の導出</summary>
    /// <param name="launch">テストの起動の特定</param>
    /// <param name="uids">テスト基盤に渡すテストの識別子</param>
    /// <returns>記録される識別子から入力 UID の位置への一対一対応か対応を証明できない失敗</returns>
    Result<Dictionary<string, int>, ReferenceFailure> ExpectedTestIds(NativeTestLaunch launch, IReadOnlyList<string> uids);
}
