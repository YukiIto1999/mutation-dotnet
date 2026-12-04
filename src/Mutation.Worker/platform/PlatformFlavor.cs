namespace Mutation.Worker;

/// <summary>Microsoft.Testing.Platform 上のテスト基盤ごとの追加引数</summary>
/// <remarks>最初の失敗での打ち切りは基盤の引数でなく server mode の取り消しで行うため、ここには持たない</remarks>
/// <param name="CommonArguments">毎回の実行に付ける引数</param>
/// <param name="SerialArguments">一つの session の中のテストを直列に走らせる引数。基盤が分からなければ不在</param>
public sealed record PlatformFlavor(IReadOnlyList<string> CommonArguments, IReadOnlyList<string>? SerialArguments)
{
    /// <summary>テスト assembly の directory からの基盤の判別</summary>
    /// <param name="testDirectory">テスト assembly の置き場</param>
    /// <returns>基盤に応じた追加引数。判別できなければ追加なし</returns>
    public static PlatformFlavor Detect(string testDirectory) =>
        File.Exists(Path.Combine(testDirectory, "TUnit.Engine.dll"))
            ? new PlatformFlavor(["--disable-logo"], ["--maximum-parallel-tests", "1"])
            : new PlatformFlavor([], null);
}
