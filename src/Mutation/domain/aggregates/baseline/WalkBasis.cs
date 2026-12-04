namespace Mutation.Domain;

/// <summary>証明付き共有実行の根拠になる、直列の不活性対照の観測</summary>
/// <remarks>
/// 一つの process でテストを一件ずつ直列に流し、始めた順とテストごとの被覆を採る
/// 証明付き共有実行はこの順をたどり、各テストを元の実行と同じ事前状態から走らせる
/// </remarks>
/// <param name="Order">テストを始めた順の連番。対照の名簿の全テストを一度ずつ含む</param>
/// <param name="Coverage">直列の実行で観測した、変異ごとの被覆テスト、static 初期化中の到達、テストの外の到達</param>
/// <param name="Roster">直列の実行で数えたテストごとの probe 呼び出し回数を持つ、対照と同じ並びの名簿</param>
/// <param name="Tests">直列の実行で測ったテストごとの所要時間を持つ、対照と同じ並びの素性</param>
/// <param name="SharedFixture">class か collection の fixture をほかのテストと共有するテスト</param>
public sealed record WalkBasis(
    IReadOnlyList<TestIndex> Order,
    CoverageMap Coverage,
    TestRoster Roster,
    IReadOnlyList<TestCaseInfo> Tests,
    IReadOnlySet<TestIndex> SharedFixture
);
