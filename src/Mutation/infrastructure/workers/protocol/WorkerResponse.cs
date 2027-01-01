using System.Text.Json.Serialization;

namespace Mutation.Protocol;

/// <summary>worker から CLI へ返す一行 JSON の応答</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Failed), "failed")]
[JsonDerivedType(typeof(Opened), "opened")]
[JsonDerivedType(typeof(Discovered), "discovered")]
[JsonDerivedType(typeof(Baselined), "baselined")]
[JsonDerivedType(typeof(SerialControlled), "serial-controlled")]
[JsonDerivedType(typeof(RunCompleted), "run")]
[JsonDerivedType(typeof(Stepped), "stepped")]
[JsonDerivedType(typeof(MatrixBatch), "matrix-batch")]
[JsonDerivedType(typeof(Done), "done")]
public abstract record WorkerResponse
{
    /// <summary>列挙した派生以外の応答を塞ぐ基底の構築</summary>
    private WorkerResponse() { }

    /// <summary>指示を処理できなかった応答</summary>
    /// <param name="Error">失敗した理由</param>
    public sealed record Failed(string Error) : WorkerResponse;

    /// <summary>init に応えるホストの開設完了</summary>
    /// <param name="Target">読み込んだ差し替え対象 assembly の path と MVID</param>
    /// <param name="Tests">テスト assembly の file の path と MVID</param>
    public sealed record Opened(AssemblyIdentity? Target = null, AssemblyIdentity? Tests = null)
        : WorkerResponse
    {
        /// <summary>全件走査の結果を対照の名簿と照合できるホスト</summary>
        public bool SupportsUnfilteredRoster { get; init; }
    }

    /// <summary>discover に応える全テストの列挙</summary>
    /// <param name="TestIds">全テストの一意識別子の列</param>
    public sealed record Discovered(IReadOnlyList<string> TestIds) : WorkerResponse
    {
        /// <summary>trait の除外の条件に一致して名簿から除いたテストの件数</summary>
        public int Excluded { get; init; }
    }

    /// <summary>baseline に応える被覆収集の結果</summary>
    /// <param name="Tests">観測した全テストの結果</param>
    /// <param name="Ambient">テストに帰属させない観測で得た変異の連番</param>
    /// <param name="BatchMs">対照の一括実行全体で観測した所要時間(テストごとの被覆収集では不在)</param>
    public sealed record Baselined(
        IReadOnlyList<WorkerTestResult> Tests,
        IReadOnlyList<int> Ambient,
        double? BatchMs = null
    ) : WorkerResponse
    {
        /// <summary>
        /// 被覆をテストごとに帰属させながら全件を一つの session で走らせた所要時間(分担したときは分担ごとの合計)
        /// テストごとに session を分けた収集と一括の対照では不在
        /// </summary>
        public double? SessionMs { get; init; }
    }

    /// <summary>全テストの成功を観測した直列の対照(serial-control への応答)</summary>
    /// <param name="Tests">
    /// 観測した全テストの結果
    /// 被覆の帰属先は単位の全テスト
    /// </param>
    /// <param name="Ambient">どの単位にも帰属させない観測で得た変異の連番</param>
    /// <param name="Units">
    /// 単位を走らせた順
    /// 各単位はテストの一意識別子を要求の並びにした列
    /// </param>
    /// <param name="SharedFixtureTests">単位の外の fixture や hook をほかのテストと共有するテストの一意識別子</param>
    public sealed record SerialControlled(
        IReadOnlyList<WorkerTestResult> Tests,
        IReadOnlyList<int> Ambient,
        IReadOnlyList<IReadOnlyList<string>> Units,
        IReadOnlyList<string> SharedFixtureTests
    ) : WorkerResponse;

    /// <summary>run に応える検査の結末</summary>
    /// <remarks>
    /// テストの一意識別子は Discovered.TestIds と同じ文字列
    /// テストの一意識別子の内訳(xunit v2 は ITestCase.UniqueID・VSTest は TestCase.Id・MTP は node の uid)
    /// survived は要求した全テストの成功を観測した場合だけ
    /// 成功も失敗も観測しないテストが残れば worker が返すのは RunCompleted でなく Failed
    /// </remarks>
    /// <param name="Outcome">結末(killed / survived / hitlimit)</param>
    /// <param name="KillerTest">
    /// 最初に失敗したテストの表示名(なければ不在)
    /// 表示名は診断用
    /// 検出テストの同定に使うのは FailedTestIds の先頭
    /// </param>
    /// <param name="ExecutedTests">実行を始めたテスト数(数えられないホストでは不在)</param>
    /// <param name="Ms">実行の所要時間</param>
    /// <param name="Reached">活性の変異の枝へ実行が一度でも入ったか(観測しないホストでは不在)</param>
    /// <param name="FailedTestIds">
    /// 失敗した全テストの一意識別子を観測順に並べた列(先頭が検出テスト)
    /// 最初の失敗で打ち切った run では観測した分だけ
    /// </param>
    /// <param name="CompletedTestIds">成功か失敗の結果まで観測した全テストの一意識別子を観測順に並べた列(skip や結果なしは対象外)</param>
    public sealed record RunCompleted(
        string Outcome,
        string? KillerTest,
        int? ExecutedTests,
        double Ms,
        bool? Reached = null,
        IReadOnlyList<string>? FailedTestIds = null,
        IReadOnlyList<string>? CompletedTestIds = null
    ) : WorkerResponse
    {
        /// <summary>途中結果との照合を要求された隔離実行の識別子</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? MatrixRunId { get; init; }

        /// <summary>事前活性化した変異の下で名簿が変わって要求の代わりに実行した変異後の全テストの識別子(名簿が変わらなければ不在)</summary>
        /// <remarks>
        /// data source の列挙を通る変異で起きる名簿の変化
        /// 完了と失敗の識別子の帰属先はこの名簿
        /// </remarks>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? MutatedRoster { get; init; }
    }

    /// <summary>step に応える一単位の実行と状態の照合の結果</summary>
    /// <remarks>
    /// 不活性の実行では照合の基準は実行前の状態
    /// 不活性の実行では次の基準は実行後の状態
    /// 変異の実行では基準を変えずに実行後の状態と照合
    /// テスト assembly だけが使う第三者の library は照合の対象外
    /// 変異 assembly が使い得る library 自身の状態だけの変化は LibraryChanges に分類
    /// </remarks>
    /// <param name="Outcome">結末(killed / survived / hitlimit)</param>
    /// <param name="Ms">単位の実行の所要時間</param>
    /// <param name="Reached">活性の変異の枝へ実行が一度でも入ったか</param>
    /// <param name="FailedTestIds">失敗したテストの一意識別子</param>
    /// <param name="Changes">対象とテストの状態・大域設定・書き込み先のうち基準から変わったものの名前(照合を求めなかった実行では空)</param>
    /// <param name="LibraryChanges">第三者の library 自身の状態だけが変わった根の名前(照合を求めなかった実行では空)</param>
    /// <param name="ExecutedTests">
    /// 実行を始めたテスト数
    /// 最初の失敗で打ち切れば実行を始めたテスト数は単位のテスト数未満
    /// 数えられないホストでは不在
    /// </param>
    public sealed record Stepped(
        string Outcome,
        double Ms,
        bool? Reached,
        IReadOnlyList<string> FailedTestIds,
        IReadOnlyList<string> Changes,
        IReadOnlyList<string> LibraryChanges,
        int? ExecutedTests
    ) : WorkerResponse;

    /// <summary>照合済みの選別前名簿に属する一通知分の途中結果</summary>
    /// <param name="RunId">要求した隔離実行の識別子</param>
    /// <param name="PassedIds">成功した UID</param>
    /// <param name="FailedIds">失敗した UID</param>
    /// <param name="Reached">通知受理時までの変異への到達</param>
    /// <param name="Fault">先行する途中結果の帰属を取り消す異常</param>
    public sealed record MatrixBatch(
        Guid RunId,
        IReadOnlyList<string> PassedIds,
        IReadOnlyList<string> FailedIds,
        bool? Reached,
        string? Fault = null
    ) : WorkerResponse;

    /// <summary>exit に応える終了の受理</summary>
    public sealed record Done : WorkerResponse;
}
