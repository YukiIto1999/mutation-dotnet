using Mutation.Protocol;

namespace Mutation.Tests;

/// <summary>連番ごとに異なる状態と所要時間を持ち、複数 shard に分かれる 16 件のテストの基準観測の台本</summary>
internal static class ShardedBaselineScript
{
    /// <summary>複数 shard の収集に使うテストの件数</summary>
    internal const int TestCount = 16;

    /// <summary>並行に走らせる worker 数</summary>
    internal const int Concurrency = 2;

    /// <summary>worker を一本だけ走らせる設定</summary>
    internal const int SingleLane = 1;

    /// <summary>テストごとに固有に被覆される変異の連番の起点</summary>
    private const int OwnMutantBase = 100;

    /// <summary>複数の shard にまたがるテストが共に被覆する変異の連番</summary>
    internal const int SharedMutant = 7;

    /// <summary>二つの shard のテストがそれぞれ static 初期化の区間で観測した変異の連番</summary>
    internal const int StaticMutant = 50;

    /// <summary>一件のテストだけが static 初期化の区間で観測した変異の連番</summary>
    internal const int StaticOnlyMutant = 51;

    /// <summary>連番 0 のテストの境界外で観測される変異連番</summary>
    internal const int AmbientOfFirstTest = 900;

    /// <summary>連番 1 のテストの境界外で観測される変異連番</summary>
    internal const int AmbientOfSecondTest = 901;

    /// <summary>StaticMutant を観測する一方の shard のテスト連番</summary>
    internal const int FirstTriggerTest = 6;

    /// <summary>二つの static 変異を観測する他方の shard のテスト連番</summary>
    internal const int SecondTriggerTest = 9;

    /// <summary>連番 0 のテストの所要時間</summary>
    private const double BaseDurationMs = 20;

    /// <summary>二進で正確に表せる所要時間の連番ごとの増分</summary>
    private const double DurationStepMs = 1.5;

    /// <summary>連番 0 のテストの probe 呼び出し回数</summary>
    private const long BaseProbeCount = 1000;

    /// <summary>連番が一つ進むごとの probe 呼び出し回数の増分</summary>
    private const long ProbeStep = 7;

    /// <summary>二つの shard にまたがる共有変異の被覆テスト連番</summary>
    internal static readonly int[] SharedCoverageTests = [2, 5, 8, 11, 14];

    /// <summary>連番順と辞書順が一致するテスト識別子の組み立て</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>収集対象のテスト識別子</returns>
    internal static string IdOf(int test) => $"suite-{test:D2}";

    /// <summary>実行時の識別子と区別する表示名の組み立て</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>テスト実行体が報告する表示名</returns>
    private static string NameOf(int test) => $"Calc.Case{test:D2}";

    /// <summary>発見対象の全テスト識別子の組み立て</summary>
    /// <returns>連番順の発見対象の識別子</returns>
    internal static string[] AllIds() => Enumerable.Range(0, TestCount).Select(IdOf).ToArray();

    /// <summary>テストごとに固有の変異連番の算出</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>他のテストと重ならない変異連番</returns>
    internal static int OwnMutant(int test) => OwnMutantBase + test;

    /// <summary>テストごとに異なる基準実行時間の算出</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>ミリ秒単位の基準実行時間</returns>
    private static double DurationOf(int test) => BaseDurationMs + (test * DurationStepMs);

    /// <summary>テストごとに異なる probe 回数の算出</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>基準実行時の probe 呼び出し回数</returns>
    private static long ProbeCountOf(int test) => BaseProbeCount + (test * ProbeStep);

    /// <summary>通常実行で被覆する固有・共有変異の組み立て</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>通常実行で被覆する変異連番の列</returns>
    private static int[] HitsOf(int test) =>
        SharedCoverageTests.Contains(test) ? [OwnMutant(test), SharedMutant] : [OwnMutant(test)];

    /// <summary>static 初期化で観測する変異連番の組み立て</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>static 初期化で観測する変異連番の列</returns>
    private static int[] StaticHitsOf(int test) =>
        test switch
        {
            FirstTriggerTest => [StaticMutant],
            SecondTriggerTest => [StaticMutant, StaticOnlyMutant],
            _ => [],
        };

    /// <summary>テストの実行境界の外で観測する変異連番の組み立て</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <returns>実行境界の外で観測する変異連番の列</returns>
    private static int[] AmbientOf(int test) =>
        test switch
        {
            0 => [AmbientOfFirstTest],
            1 => [AmbientOfSecondTest],
            _ => [],
        };

    /// <summary>台本の worker が返すテスト観測の組み立て</summary>
    /// <param name="test">0 起点のテスト連番</param>
    /// <param name="passed">無変異で成功したか</param>
    /// <returns>実行状態と被覆を含むテスト一件の観測</returns>
    internal static WorkerTestResult Observation(int test, bool passed = true) =>
        new(
            IdOf(test),
            NameOf(test),
            DurationOf(test),
            passed ? WorkerContract.StatusPassed : WorkerContract.StatusFailed,
            HitsOf(test),
            ProbeCountOf(test),
            StaticHitsOf(test)
        );

    /// <summary>テストごとの基準観測の台本の組み立て</summary>
    /// <param name="tests">観測を用意する 0 起点のテスト連番</param>
    /// <param name="failed">成功しなかったと答えるテスト連番</param>
    /// <returns>テスト識別子ごとの観測応答</returns>
    internal static IEnumerable<(string Key, WorkerResponse Answer)> BaselineScript(
        IEnumerable<int> tests,
        params int[] failed
    ) =>
        tests.Select(test =>
            ScriptedWorkerRun.BaselineAnswer(
                Observation(test, !failed.Contains(test)),
                AmbientOf(test)
            )
        );
}
