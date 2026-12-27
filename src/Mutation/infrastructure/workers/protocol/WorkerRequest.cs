using System.Text.Json.Serialization;

namespace Mutation.Protocol;

/// <summary>CLI から worker へ送る一行 JSON の指示</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "cmd")]
[JsonDerivedType(typeof(Init), "init")]
[JsonDerivedType(typeof(Discover), "discover")]
[JsonDerivedType(typeof(Baseline), "baseline")]
[JsonDerivedType(typeof(SerialControl), "serial-control")]
[JsonDerivedType(typeof(Run), "run")]
[JsonDerivedType(typeof(Step), "step")]
[JsonDerivedType(typeof(Shutdown), "exit")]
public abstract record WorkerRequest
{
    /// <summary>列挙した派生以外の指示を塞ぐ基底の構築</summary>
    private WorkerRequest() { }

    /// <summary>テストホストを開く指示</summary>
    /// <param name="TestAssembly">テスト assembly の絶対 path</param>
    /// <param name="MutatedDirectory">変異 assembly の置き場</param>
    /// <param name="TargetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="Instruction">対象の切替クラスが起動時に従ったはずの指示。切替コードのない元の assembly を使う対照では不在</param>
    public sealed record Init(
        string TestAssembly,
        string MutatedDirectory,
        string TargetAssemblyName,
        string? Instruction
    ) : WorkerRequest
    {
        /// <summary>このテスト assembly のビルドで MTP 実行体と宣言された場合の明示起動</summary>
        public bool TestingPlatformApplication { get; init; }

        /// <summary>発見した名簿から除くテストの trait の条件。空なら何も除かない</summary>
        public IReadOnlyList<ExcludedTrait> ExcludedTraits { get; init; } = [];
    }

    /// <summary>全テストの一意識別子を列挙する指示</summary>
    public sealed record Discover : WorkerRequest;

    /// <summary>無変異の対照としてテストを実行する指示</summary>
    /// <param name="TestIds">対象にするテストの一意識別子の列</param>
    /// <param name="AttributeCoverage">review の選択用にテストごとの被覆を収集する指定。偽なら同じ fixture の寿命で要求全体を一括実行</param>
    public sealed record Baseline(IReadOnlyList<string> TestIds, bool AttributeCoverage)
        : WorkerRequest
    {
        /// <summary>TestIds が名簿の全件ではなく、分担して被覆を採る一部である指定。偽なら、発見した名簿が TestIds と一致しなければ失敗</summary>
        public bool Shard { get; init; }
    }

    /// <summary>証明付き共有実行の根拠にするため、全テストを単位ごとに一回ずつ直列に実行する無変異の対照の指示</summary>
    /// <param name="TestIds">対象にするテストの一意識別子の列。単位の中の要求の順もこの並び</param>
    /// <param name="CostsMs">TestIds と同じ並びの、テストごとの所要時間。指定すれば合計の短い単位から、不在なら TestIds での最初の出現の順に走らせる</param>
    public sealed record SerialControl(
        IReadOnlyList<string> TestIds,
        IReadOnlyList<double>? CostsMs = null
    ) : WorkerRequest;

    /// <summary>一変異を活性化して選択テストを実行する指示</summary>
    /// <param name="MutantId">活性化する変異の連番</param>
    /// <param name="TestIds">実行するテストの一意識別子の列</param>
    /// <param name="HitLimit">probe 呼び出し上限。環境変数で活性化済みの worker では不在</param>
    /// <param name="AllFailures">最初の失敗で打ち切らず全テストの失敗と完了を返す実行の指定</param>
    public sealed record Run(
        int MutantId,
        IReadOnlyList<string> TestIds,
        long? HitLimit = null,
        bool AllFailures = false
    ) : WorkerRequest
    {
        /// <summary>発見した全テストを要求した隔離実行での名簿照合</summary>
        public bool RequireFullRoster { get; init; }

        /// <summary>要求したテストが変異の下の名簿から消えたとき、変異後の名簿を走らせずに失敗とする指定</summary>
        public bool Partial { get; init; }

        /// <summary>厳密な全件行列の途中報告を受け取る隔離実行の識別子</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? MatrixRunId { get; init; }
    }

    /// <summary>証明付き共有実行で、一つの単位のテストを現在の process の状態から順に実行する指示</summary>
    /// <param name="TestIds">実行する単位のテストの一意識別子。直列の対照と同じ並び</param>
    /// <param name="MutantId">活性化する変異の連番。負なら全て不活性</param>
    /// <param name="HitLimit">probe 呼び出しの上限。不活性の実行では不在</param>
    /// <param name="Observe">実行の前後の process の状態を指紋で照合する指定。偽なら照合の基準を失効させる</param>
    public sealed record Step(
        IReadOnlyList<string> TestIds,
        int MutantId = -1,
        long? HitLimit = null,
        bool Observe = false
    ) : WorkerRequest;

    /// <summary>worker を終了する指示</summary>
    public sealed record Shutdown : WorkerRequest;
}
