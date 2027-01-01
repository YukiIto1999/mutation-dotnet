using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>基準経路の port を一つで演じ適用中の変異ごとに build とテストの結末を決めて呼び出しを記録する代役</summary>
/// <remarks>
/// file system には触れない代役
/// path は実在しない一時 directory の下の文字列としての扱い
/// </remarks>
internal sealed partial class ReferenceScene
    : IReferenceWorkspaces,
        IReferenceBuilds,
        IReferenceMutants,
        INativeTestRuns,
        IReferenceReports
{
    /// <summary>無変異の build を指す名前</summary>
    public const string Original = "original";

    /// <summary>元の build と変異の build が既定で記録するテストの識別子</summary>
    public const string TestId = "t-add";

    /// <summary>作業領域に適用中の変異の鍵(原本のままなら不在)</summary>
    private string? applied;

    /// <summary>最後に build した変異の鍵か <see cref="Original"/></summary>
    private string built = Original;

    /// <summary>原本を写した回数</summary>
    private int materialized;

    /// <summary>実在しない path の根</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "reference-scene");

    /// <summary>元の対象とテストの project</summary>
    public TargetProjects Projects =>
        new(
            Path.Combine(Root, "src", "Target", "Target.csproj"),
            Path.Combine(Root, "src", "Tests", "Tests.csproj"),
            "Debug"
        );

    /// <summary>複写から除いた Git の無視対象の絶対 path</summary>
    public IReadOnlyList<string> IgnoredPaths { get; set; } = [];

    /// <summary>
    /// 作業領域の配置
    /// 対象の二つの文書と二つの project を写す配置
    /// </summary>
    public ReferenceLayout Layout =>
        new(
            Path.Combine(Root, "scratch"),
            Path.Combine(Root, "scratch", "source"),
            Path.Combine(Root, "scratch", "ws"),
            Path.Combine(Root, "src"),
            [Path.Combine(Root, "src")],
            [
                Path.Combine("Target", "Rules.cs"),
                Path.Combine("Target", "Other.cs"),
                Path.Combine("Target", "Target.csproj"),
                Path.Combine("Tests", "Tests.csproj"),
            ],
            []
        )
        {
            IgnoredPaths = IgnoredPaths,
        };

    /// <summary>元の build のテストの起動</summary>
    public NativeTestLaunch Launch { get; set; } =
        new(NativeRunner.TestingPlatformApplication, "Tests.csproj", "Tests.dll", "Debug");

    /// <summary>元の build の compile から列挙できる候補</summary>
    public IReadOnlyList<ReferenceMutant> Candidates { get; set; } = [];

    /// <summary>作業領域の用意の失敗</summary>
    public ReferenceFailure? PrepareFailure { get; set; }

    /// <summary>最初の複写より後の写し直しの失敗</summary>
    public ReferenceFailure? RecopyFailure { get; set; }

    /// <summary>文書の書き戻しの失敗</summary>
    public ReferenceFailure? RestoreFailure { get; set; }

    /// <summary>鍵ごとの編集の適用の失敗</summary>
    public Dictionary<string, ReferenceFailure> ApplyFailures { get; } = [];

    /// <summary><see cref="Original"/> か鍵ごとの build の失敗</summary>
    public Dictionary<string, ReferenceFailure> BuildFailures { get; } = [];

    /// <summary>
    /// build の結末を返すたびに build した鍵か <see cref="Original"/> を受けて呼ぶ処理
    /// 次の build の結末を変えられる処理
    /// </summary>
    public Action<string> OnBuilt { get; set; } = _ => { };

    /// <summary>元と異なるテストの起動(鍵ごと)</summary>
    public Dictionary<string, NativeTestLaunch> Launches { get; } = [];

    /// <summary><see cref="Original"/> か鍵ごとのテストの実行(無ければ <see cref="TestId"/> 一件の成功)</summary>
    public Dictionary<string, NativeTestRun> Outcomes { get; } = [];

    /// <summary>元の名簿の UID から導いた識別子の対応(不在なら導出を確かめられない起動)</summary>
    public Result<Dictionary<string, int>, ReferenceFailure>? Roster { get; set; }

    /// <summary>元の名簿の UID を結果の識別子へ対応させられない理由</summary>
    public ReferenceFailure? UnmappedIds { get; set; }

    /// <summary>集約走行の対象を compile した csc(不在なら検査器にかけない扱い)</summary>
    public CscInvocation? Subject { get; set; }

    /// <summary>鍵ごとの検査器の結果(無ければ検査器の使用不可)</summary>
    public Dictionary<string, ProbeOutcome> Probes { get; } = [];

    /// <summary>検査器にかけた変異の鍵</summary>
    public List<string?> Probed { get; } = [];

    /// <summary>テストを実行するたびに呼ぶ処理(受け取るのは build した鍵か <see cref="Original"/>)</summary>
    public Action<string> OnRun { get; set; } = _ => { };

    /// <summary>作業領域を用意した回数</summary>
    public int Prepared { get; private set; }

    /// <summary>作業領域を消した回数</summary>
    public int Removed { get; private set; }

    /// <summary>build した鍵か <see cref="Original"/> と binlog の置き場の順の記録</summary>
    public List<(string Built, string Evidence)> Builds { get; } = [];

    /// <summary>テストの実行の順の記録</summary>
    public List<(
        string Built,
        IReadOnlyList<string> Uids,
        string Results,
        string? Published
    )> Runs { get; } = [];

    /// <summary>列挙を求められた文書と演算子</summary>
    public List<(
        IReadOnlySet<string> Documents,
        IReadOnlyList<string>? Operators
    )> Enumerated { get; } = [];

    /// <summary>書き出した判定</summary>
    public List<ReferenceResult> Written { get; } = [];

    /// <summary>対象の文書の元の絶対 path</summary>
    /// <param name="name">Target の下の file 名</param>
    /// <returns>元の root の下の path</returns>
    public string Document(string name) => Path.Combine(Root, "src", "Target", name);

    /// <summary>鍵を持つか持たない候補</summary>
    /// <param name="key">鍵(単体の編集で表せなければ不在)</param>
    /// <param name="document">Target の下の file 名</param>
    /// <param name="operatorName">演算子の名前</param>
    /// <returns>作業領域の文書を指す候補</returns>
    public ReferenceMutant Candidate(
        string? key,
        string document = "Rules.cs",
        string operatorName = "BinaryOperatorMutator"
    ) =>
        new(
            key,
            operatorName,
            $"Target/{document}",
            Layout.ToWorkspace(Document(document)),
            "00",
            new SourceSpan(1, 1, 1, 6),
            "a + b",
            "a - b",
            null,
            new ReferenceEdit(null, null)
        );

    /// <summary>単独の reference の入力</summary>
    /// <param name="key">変異の鍵(一覧なら不在)</param>
    /// <param name="uids">実行するテストの識別子</param>
    /// <returns>出力先を Root の下に置いた入力</returns>
    public ReferenceRequest Request(string? key, params string[] uids) =>
        new(
            Projects,
            [],
            null,
            Path.Combine(Root, "out"),
            key,
            uids,
            TimeSpan.FromMinutes(1),
            false
        );

    /// <inheritdoc/>
    public Result<ReferenceLayout, ReferenceFailure> Prepare(
        IReadOnlyList<string> roots,
        string? scratch,
        IReadOnlyList<string> projects,
        IgnoredOmissions omissions,
        string output
    )
    {
        Prepared++;
        return PrepareFailure is { } failure ? Result.Failed(failure) : Result.Succeeded(Layout);
    }

    /// <inheritdoc/>
    public Result<ReferenceLayout, ReferenceFailure> Materialize(ReferenceLayout layout)
    {
        applied = null;
        return ++materialized > 1 && RecopyFailure is { } failure
            ? Result.Failed(failure)
            : Result.Succeeded(layout);
    }

    /// <inheritdoc/>
    public ReferenceFailure? CheckIgnoredInputs(ReferenceLayout layout, string binlog) => null;

    /// <inheritdoc/>
    public Result<ReferenceLayout, ReferenceFailure> Apply(
        ReferenceLayout layout,
        ReferenceMutant mutant
    )
    {
        applied = mutant.Key;
        return ApplyFailures.TryGetValue(mutant.Key!, out var failure)
            ? Result.Failed(failure)
            : Result.Succeeded(layout);
    }

    /// <inheritdoc/>
    public ReferenceFailure? Restore(ReferenceLayout layout, string document)
    {
        applied = null;
        return RestoreFailure;
    }

    /// <inheritdoc/>
    public WorkspaceMark Mark(ReferenceLayout layout) =>
        new(new Dictionary<string, FileStamp>(), new HashSet<string>());

    /// <inheritdoc/>
    public ReferenceFailure? Settle(ReferenceLayout layout, WorkspaceMark mark) => null;

    /// <inheritdoc/>
    public void Remove(ReferenceLayout layout) => Removed++;

    /// <inheritdoc/>
    public string WriteCandidates(string outputDirectory, ReferenceCatalog catalog) =>
        Path.Combine(outputDirectory, "candidates.json");

    /// <inheritdoc/>
    public string WriteResult(string outputDirectory, ReferenceResult result)
    {
        Written.Add(result);
        return Path.Combine(outputDirectory, "result.json");
    }

    /// <inheritdoc/>
    public string WriteProbe(string outputDirectory, Mutant mutant, string detail) =>
        Path.Combine(outputDirectory, "probe.json");

    /// <inheritdoc/>
    public string WriteSwap(
        string outputDirectory,
        Mutant mutant,
        IReadOnlyList<CompiledAssembly> assemblies,
        NativeTestRun run,
        ReferenceVerdict verdict
    ) => throw new NotSupportedException();
}
