namespace Mutation.Domain;

/// <summary>基準実行(無変異のテスト実行)で観測したテストの素性と名簿と被覆の集約</summary>
/// <remarks>
/// 発見した全テストが成功した実行だけを表す集約
/// 一件でも成功しなければ対象の失敗となり集約の作成なし
/// </remarks>
public sealed record BaselineProfile
{
    /// <summary>集約の構築(素性と名簿の件数の一致を検証)</summary>
    /// <param name="tests">連番順のテストの素性</param>
    /// <param name="roster">連番順のテストの名簿</param>
    /// <param name="coverage">変異と被覆テストの対応表</param>
    /// <param name="suiteMs">
    /// 全テストの所要時間の実測
    /// 一括の実行ではその全体
    /// 分担観測ではテストごとの合計
    /// </param>
    /// <exception cref="ArgumentException">素性と名簿の件数が食い違うときに送出</exception>
    public BaselineProfile(
        IReadOnlyList<TestCaseInfo> tests,
        TestRoster roster,
        CoverageMap coverage,
        double suiteMs
    )
    {
        if (tests.Count != roster.Ids.Count)
        {
            throw new ArgumentException(
                $"テストの素性 {tests.Count} 件と名簿 {roster.Ids.Count} 件が食い違う",
                nameof(tests)
            );
        }

        Tests = tests;
        Roster = roster;
        Coverage = coverage;
        SuiteMs = suiteMs;
    }

    /// <summary>判定する変異が一件も無くテストを走らせなかった対象の空の観測</summary>
    public static BaselineProfile None { get; } =
        new([], new TestRoster([], []), CoverageMap.None, 0);

    /// <summary>連番順のテストの素性</summary>
    public IReadOnlyList<TestCaseInfo> Tests { get; }

    /// <summary>連番順のテストの名簿</summary>
    public TestRoster Roster { get; }

    /// <summary>変異と被覆テストの対応表</summary>
    public CoverageMap Coverage { get; }

    /// <summary>
    /// 全テストの所要時間の実測
    /// 全テストを走らせる変異一件の実行時間予算の基
    /// </summary>
    /// <remarks>
    /// 全件を一つの session で走らせたときは fixture などテスト境界外の時間を含む全体
    /// テストごとに分けて観測したときはその合計
    /// </remarks>
    public double SuiteMs { get; }

    /// <summary>基準実行の process 一つが子 process まで含めて使った常駐メモリの最大(測れない機では不在)</summary>
    public long? HostPeakBytes { get; init; }

    /// <summary>証明付き共有実行の根拠になる直列の対照の観測(観測できないホストでは不在)</summary>
    public WalkBasis? Walk { get; init; }

    /// <summary>直列の対照を試みて使えなかった理由(試みていないか使えた場合は不在)</summary>
    public string? WalkAbsence { get; init; }

    /// <summary>trait の除外の条件に一致して名簿から除いたテストの件数</summary>
    public int ExcludedTests { get; init; }
}
