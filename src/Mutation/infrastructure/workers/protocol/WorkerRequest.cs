using System.Text.Json.Serialization;

namespace Mutation.Protocol;

/// <summary>CLI から worker へ送る一行 JSON の指示</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "cmd")]
[JsonDerivedType(typeof(Init), "init")]
[JsonDerivedType(typeof(Discover), "discover")]
[JsonDerivedType(typeof(Baseline), "baseline")]
[JsonDerivedType(typeof(Run), "run")]
[JsonDerivedType(typeof(Step), "step")]
[JsonDerivedType(typeof(Shutdown), "exit")]
public abstract record WorkerRequest
{
    /// <summary>列挙した派生以外の指示を塞ぐ基底の構築</summary>
    private WorkerRequest()
    {
    }

    /// <summary>テストホストを開く指示</summary>
    /// <param name="TestAssembly">テスト assembly の絶対 path</param>
    /// <param name="MutatedDirectory">変異 assembly の置き場</param>
    /// <param name="TargetAssemblyName">差し替え対象 assembly の単純名</param>
    /// <param name="Original">切替コードのない元の assembly を使う対照の指定</param>
    public sealed record Init(string TestAssembly, string MutatedDirectory, string TargetAssemblyName, bool Original = false) : WorkerRequest
    {
        /// <summary>このテスト assembly のビルドで MTP 実行体と宣言された場合の明示起動</summary>
        public bool TestingPlatformApplication { get; init; }
    }

    /// <summary>全テストの一意識別子を列挙する指示</summary>
    public sealed record Discover : WorkerRequest;

    /// <summary>無変異の対照としてテストを実行する指示</summary>
    /// <param name="TestIds">対象にするテストの一意識別子の列</param>
    /// <param name="AttributeCoverage">review の選択用にテストごとの被覆を収集する指定。偽なら同じ fixture の寿命で要求全体を一括実行</param>
    public sealed record Baseline(IReadOnlyList<string> TestIds, bool AttributeCoverage) : WorkerRequest
    {
        /// <summary>全件対照でのテスト間の独立性の検査</summary>
        public bool CheckIndependence { get; init; }

        /// <summary>選択ではなく名簿照合に使う全件対照の指定</summary>
        public bool RequireFullRoster { get; init; }

        /// <summary>テストを直列に一件ずつ実行した順と、fixture を共有するテストを返す指定</summary>
        public bool RecordOrder { get; init; }
    }

    /// <summary>一変異を活性化して選択テストを実行する指示</summary>
    /// <param name="MutantId">活性化する変異の連番</param>
    /// <param name="TestIds">実行するテストの一意識別子の列</param>
    /// <param name="HitLimit">probe 呼び出し上限。環境変数で活性化済みの worker では不在</param>
    /// <param name="AllFailures">最初の失敗で打ち切らず全テストの失敗と完了を返す実行の指定</param>
    public sealed record Run(int MutantId, IReadOnlyList<string> TestIds, long? HitLimit = null, bool AllFailures = false)
        : WorkerRequest
    {
        /// <summary>発見した全テストを要求した隔離実行での名簿照合</summary>
        public bool RequireFullRoster { get; init; }

        /// <summary>厳密な全件行列の途中報告を受け取る隔離実行の識別子</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? MatrixRunId { get; init; }

        /// <summary>同じ実行体で独立性を確認したテストだけを許す指定</summary>
        public string? IndependenceFingerprint { get; init; }
    }

    /// <summary>証明付き共有実行で、一つのテストだけを現在の process の状態から実行する指示</summary>
    /// <param name="TestId">実行するテストの一意識別子</param>
    /// <param name="MutantId">活性化する変異の連番。負なら全て不活性</param>
    /// <param name="HitLimit">probe 呼び出しの上限。不活性の実行では不在</param>
    /// <param name="Observe">実行の前後の process の状態を指紋で照合する指定。偽なら照合の基準を失効させる</param>
    public sealed record Step(string TestId, int MutantId = -1, long? HitLimit = null, bool Observe = false) : WorkerRequest;

    /// <summary>worker を終了する指示</summary>
    public sealed record Shutdown : WorkerRequest;
}
