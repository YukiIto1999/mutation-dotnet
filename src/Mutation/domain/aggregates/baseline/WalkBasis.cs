namespace Mutation.Domain;

/// <summary>証明付き共有実行の根拠になる、直列の不活性対照の観測</summary>
/// <remarks>
/// 一つの process でテストを単位ごとに直列に流し、走らせた順とテストごとの被覆を採る
/// 単位は fixture や hook の寿命を保つまとまり (test class など) かテスト一件で、証明付き共有実行も同じ単位で順をたどる
/// </remarks>
/// <param name="Units">単位を走らせた順。各単位は対照の名簿のテストの連番の列で、全テストをちょうど一度ずつ含む</param>
/// <param name="Coverage">直列の実行で観測した、変異ごとの被覆テスト、static 初期化中の到達、テストの外の到達</param>
/// <param name="Roster">直列の実行で数えたテストごとの probe 呼び出し回数を持つ、対照と同じ並びの名簿</param>
/// <param name="Tests">直列の実行で測ったテストごとの所要時間を持つ、対照と同じ並びの素性</param>
/// <param name="SharedFixture">単位の外の fixture か hook をほかのテストと共有するテスト</param>
public sealed record WalkBasis(
    IReadOnlyList<IReadOnlyList<TestIndex>> Units,
    CoverageMap Coverage,
    TestRoster Roster,
    IReadOnlyList<TestCaseInfo> Tests,
    IReadOnlySet<TestIndex> SharedFixture
)
{
    /// <summary>単位のテストの、対照の名簿での一意識別子</summary>
    /// <param name="position">単位の走らせた順の位置</param>
    /// <returns>単位のテストの並びの識別子</returns>
    public string[] Ids(int position) => [.. Units[position].Select(Roster.Id)];

    /// <summary>単位の直列の実行での所要時間</summary>
    /// <param name="position">単位の走らせた順の位置</param>
    /// <returns>単位のテストの所要時間の和</returns>
    public double CostMs(int position) => Units[position].Sum(test => Tests[test.Value].BaselineMs);
}
