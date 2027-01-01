namespace Mutation.Domain;

/// <summary>証明付き共有実行の根拠になる直列の不活性対照の観測</summary>
/// <remarks>
/// 一つの process でテストを単位ごとに直列に流して走らせた順とテストごとの被覆を記録
/// 単位は fixture や hook の寿命を保つまとまり (test class など) かテスト一件
/// 証明付き共有実行でも同じ単位でその順をたどって実行
/// </remarks>
/// <param name="Units">
/// 単位を走らせた順
/// 各単位は対照の名簿にあるテストの連番の列
/// 全テストをちょうど一度ずつ含む単位の並び
/// </param>
/// <param name="Coverage">直列の実行で観測した変異ごとの被覆テスト・static 初期化中の到達・テストの外の到達</param>
/// <param name="Roster">
/// 対照と同じ並びの名簿
/// 直列の実行で数えたテストごとの probe 呼び出し回数を保持
/// </param>
/// <param name="Tests">
/// 対照と同じ並びの素性
/// 直列の実行で測ったテストごとの所要時間を保持
/// </param>
/// <param name="SharedFixture">単位の外の fixture か hook をほかのテストと共有するテスト</param>
public sealed record WalkBasis(
    IReadOnlyList<IReadOnlyList<TestIndex>> Units,
    CoverageMap Coverage,
    TestRoster Roster,
    IReadOnlyList<TestCaseInfo> Tests,
    IReadOnlySet<TestIndex> SharedFixture
)
{
    /// <summary>対照の名簿で単位内のテストを示す一意識別子</summary>
    /// <param name="position">単位の走らせた順の位置</param>
    /// <returns>単位のテストの並びの識別子</returns>
    public string[] Ids(int position) => [.. Units[position].Select(Roster.Id)];

    /// <summary>単位の直列の実行での所要時間</summary>
    /// <param name="position">単位の走らせた順の位置</param>
    /// <returns>単位のテストの所要時間の和</returns>
    public double CostMs(int position) => Units[position].Sum(test => Tests[test.Value].BaselineMs);
}
