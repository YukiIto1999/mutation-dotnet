using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>基準経路の一回の操作の入力</summary>
/// <param name="Projects">元の対象とテストの project</param>
/// <param name="Roots">
/// 複写する root の絶対 path
/// 空なら対象とテストと参照先の project を含む git の作業木の root
/// </param>
/// <param name="Scratch">作業 directory(不在なら一時 directory の下に作成)</param>
/// <param name="Output">報告を書く出力 directory</param>
/// <param name="MutantKey">実行する単体変異の鍵(不在なら書くのは候補の一覧だけ)</param>
/// <param name="TestUids">実行するテストの識別子(空なら全件)</param>
/// <param name="Timeout">子 process 一つの期限</param>
/// <param name="KeepWorkspace">走行の後に作業 directory を残すか</param>
public sealed record ReferenceRequest(
    TargetProjects Projects,
    IReadOnlyList<string> Roots,
    string? Scratch,
    string Output,
    string? MutantKey,
    IReadOnlyList<string> TestUids,
    TimeSpan Timeout,
    bool KeepWorkspace
)
{
    /// <summary>一覧の作成や鍵の再現に用いる演算子の名前の列</summary>
    /// <remarks>未指定時は既定の演算子集合</remarks>
    public IReadOnlyList<string>? Operators { get; init; }

    /// <summary>対象とテストが推移的に参照する project の絶対 path(作業領域の中での写し先は元と同じ相対の位置)</summary>
    public IReadOnlyList<string> ReferencedProjects { get; init; } = [];

    /// <summary>作業領域へ写す project(対象・テスト・参照先の順)</summary>
    internal IReadOnlyList<string> CopiedProjects =>
        [Projects.ProjectPath, Projects.TestProjectPath, .. ReferencedProjects];

    /// <summary>集約走行で報告が参照しない中間物の置き場</summary>
    internal string? DiagnosticOutput { get; init; }

    /// <summary>
    /// 利用者が指定した出力先の全体
    /// 中の file は道具が書いたもので build とテストの入力に数えないもの
    /// </summary>
    /// <value>集約走行では変異ごとの報告の出力先を含む directory</value>
    public string OutputRoot { get; init; } = Output;

    /// <summary>build とテストが読まないと利用者が宣言した Git の無視対象で根拠を確かめずに作業領域から省くもの</summary>
    public IgnoredOmissions OmittedIgnored { get; init; } = IgnoredOmissions.None;

    /// <summary>候補を列挙する元の文書の絶対パス(未指定なら複写した対象の全ソース)</summary>
    public string? SelectedDocument { get; init; }

    /// <summary>無変異 worker の観測か配備済みのテストの native 実行で得た同じ対象の元の名簿</summary>
    internal IReadOnlyList<TestCaseInfo> ObservedTests { get; init; } = [];

    /// <summary>
    /// テストの識別子を指定しない実行で全件の代わりに走らせる元の名簿の識別子
    /// trait で除いたテストがあるときだけ存在
    /// </summary>
    /// <remarks>
    /// 指定しない実行の結果を照合する根拠は元の名簿との一致だけ
    /// 全件を走らせると除いたテストの結果が混ざるため照合不能
    /// </remarks>
    internal IReadOnlyList<string>? RosterSelection { get; init; }
}

/// <summary>基準経路が列挙した候補の一覧</summary>
/// <param name="Projects">元の対象とテストの project</param>
/// <param name="Layout">作業領域の配置</param>
/// <param name="Candidates">文書順と演算子順の候補</param>
public sealed record ReferenceCatalog(
    TargetProjects Projects,
    ReferenceLayout Layout,
    IReadOnlyList<ReferenceMutant> Candidates
);

/// <summary>単体変異一件の判定とその根拠の観測</summary>
/// <param name="Projects">元の対象とテストの project</param>
/// <param name="Layout">作業領域の配置</param>
/// <param name="Mutant">実行した候補</param>
/// <param name="Launch">テストの起動の特定</param>
/// <param name="TestUids">指定したテストの識別子(空なら全件)</param>
/// <param name="Baseline">元の build の実行</param>
/// <param name="Mutated">変異の build の実行(build できなかったか元の実行が使えなければ不在)</param>
/// <param name="MutantBuildFailure">変異の build の失敗(build できたか試していなければ不在)</param>
/// <param name="Verdict">判定</param>
public sealed record ReferenceResult(
    TargetProjects Projects,
    ReferenceLayout Layout,
    ReferenceMutant Mutant,
    NativeTestLaunch Launch,
    IReadOnlyList<string> TestUids,
    NativeTestRun Baseline,
    NativeTestRun? Mutated,
    ReferenceFailure? MutantBuildFailure,
    ReferenceVerdict Verdict
);

/// <summary>基準経路の一回の操作の結果</summary>
[Closed]
public abstract record ReferenceOutcome
{
    /// <summary>列挙した派生以外の結果を塞ぐ基底の構築</summary>
    private ReferenceOutcome() { }

    /// <summary>候補の一覧を書いた結果</summary>
    /// <param name="ReportPath">書き出した file の path</param>
    /// <param name="Count">候補の数</param>
    /// <param name="Executable">鍵を持ち単体の source 編集で実行できる候補の数</param>
    public sealed record Listed(string ReportPath, int Count, int Executable) : ReferenceOutcome;

    /// <summary>単体変異一件を判定した結果</summary>
    /// <param name="Observation">
    /// 判定
    /// 比較した元と変異の native 実行
    /// </param>
    /// <param name="ReportPath">書き出した file の path</param>
    public sealed record Judged(ReferenceResult Observation, string ReportPath) : ReferenceOutcome
    {
        /// <summary>判定</summary>
        public ReferenceVerdict Verdict => Observation.Verdict;

        /// <summary>元の名簿が一対一に一致した場合の結果の識別子から元の名簿の位置への対応</summary>
        internal IReadOnlyDictionary<string, int>? RosterPositions { get; init; }
    }
}
