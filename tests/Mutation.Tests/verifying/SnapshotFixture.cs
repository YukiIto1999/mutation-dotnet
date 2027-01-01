using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Snapshot;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>変異三件を持つ一対象の保存を一時 directory に置いた検査環境</summary>
/// <remarks>
/// 全ての変異を一つのソースに配置
/// 名簿の先頭のテストが全ての変異を被覆
/// 保存の置き場所は一時 directory の中
/// </remarks>
internal sealed class SnapshotFixture : IDisposable
{
    /// <summary>この環境の一時 directory</summary>
    private readonly string directory = Directory
        .CreateTempSubdirectory("mutation-snapshot-facts")
        .FullName;

    /// <summary>保存を持つ対象の名前</summary>
    public const string TargetName = "T";

    /// <summary>名簿の先頭のテストの表示名</summary>
    public const string TestName = "Calc.Add";

    /// <summary>生成入力の指紋として保存に添える値</summary>
    public const string Fingerprint = "fingerprint";

    /// <summary>入力の閉包の同一性として保存に添える値</summary>
    public const string ClosureIdentity = "closure";

    /// <summary>単体の source での検査が build し直す全 project の入力の同一性として保存に添える値</summary>
    public const string ReplayIdentity = "replay";

    /// <summary>保存に添える再利用の同一性</summary>
    public static ReuseIdentity Identity { get; } =
        new(ClosureIdentity, Fingerprint, Result.Succeeded(ReplayIdentity));

    /// <summary>変異三件を持つ環境の作成</summary>
    public SnapshotFixture()
    {
        Mutants = [Mutant(0, "a - b"), Mutant(1, "a * b"), Mutant(2, "a / b")];
        Roster = new TestRoster(["test-0"], [10]);
        Coverage = new CoverageMap(
            Mutants.ToDictionary(m => m.Id, _ => (IReadOnlyList<TestIndex>)[new TestIndex(0)]),
            new HashSet<MutantId>(),
            null
        );
        Baseline = new BaselineProfile(
            [new TestCaseInfo(new TestIndex(0), TestName, 1)],
            Roster,
            Coverage,
            1
        );
    }

    /// <summary>変異を置いたソースの絶対 path</summary>
    public string SourcePath => Path.Combine(directory, "Target.cs");

    /// <summary>
    /// この環境を出力先とする走行での出力先の絶対 path
    /// 対象の名前は <see cref="TargetName"/>
    /// </summary>
    public string OutputDirectory => directory;

    /// <summary>保存 file の絶対 path</summary>
    public string SnapshotPath => Path.Combine(directory, "work", TargetName, "snapshot.json");

    /// <summary>追記の記録の絶対 path</summary>
    public string JournalPath =>
        Path.Combine(directory, "work", TargetName, "snapshot.verdicts.jsonl");

    /// <summary>連番 0 から 2 の変異</summary>
    public IReadOnlyList<Mutant> Mutants { get; }

    /// <summary>テスト一件の名簿</summary>
    public TestRoster Roster { get; }

    /// <summary>三件の変異の被覆表</summary>
    public CoverageMap Coverage { get; }

    /// <summary>テスト一件の基準実行の観測</summary>
    public BaselineProfile Baseline { get; }

    /// <summary>指定の判定を持つ保存の内容</summary>
    /// <param name="verdicts">変異の連番から判定への対応</param>
    /// <returns>この環境の対象の保存の内容</returns>
    public SnapshotSaveRequest Request(params (int Id, MutantVerdict Verdict)[] verdicts) =>
        new(
            Mutants,
            verdicts.ToDictionary(pair => new MutantId(pair.Id), pair => pair.Verdict),
            Baseline,
            Result.Succeeded(Identity),
            SnapshotPath
        );

    /// <summary>この環境の変異と観測で保存から継承できる判定を求める入力</summary>
    /// <param name="identity">今回の再利用の同一性か確かめられなかった入力のどちらか</param>
    /// <returns>この環境の対象の継承の入力</returns>
    public InheritanceQuery Query(Result<ReuseIdentity, UnverifiedInput> identity) =>
        new(SnapshotPath, identity, Mutants, Baseline);

    /// <summary>この環境の変異と観測を使い指定の再利用の同一性で継承できる判定を求める入力</summary>
    /// <param name="identity">今回の再利用の同一性</param>
    /// <returns>この環境の対象の継承の入力</returns>
    public InheritanceQuery Query(ReuseIdentity identity) => Query(Result.Succeeded(identity));

    /// <summary>この環境の保存との完全一致で再構築した前回の結果(一致しなければ不在)</summary>
    /// <param name="snapshots">保存の読み書き</param>
    /// <param name="identity">今回の再利用の同一性か確かめられなかった入力のどちらか</param>
    /// <returns>再構築した結果</returns>
    public TargetResult? Rebuild(
        Snapshots snapshots,
        Result<ReuseIdentity, UnverifiedInput> identity
    ) => snapshots.TryRebuild(SnapshotPath, identity, TargetName);

    /// <summary>この環境の再利用の同一性で再構築した前回の結果(一致しなければ不在)</summary>
    /// <param name="snapshots">保存の読み書き</param>
    /// <returns>再構築した結果</returns>
    public TargetResult? Rebuild(Snapshots snapshots) =>
        Rebuild(snapshots, Result.Succeeded(Identity));

    /// <summary>この環境の保存と追記の記録からこの環境の再利用の同一性で継承できる判定</summary>
    /// <param name="snapshots">保存の読み書き</param>
    /// <returns>継承できる判定</returns>
    public IReadOnlyDictionary<MutantId, MutantVerdict> Inherit(Snapshots snapshots) =>
        snapshots.Inherit(Query(Identity)).Verdicts;

    /// <summary>この環境の変異と実ファイルの保存を使って判定まで workflow を通す一対象の代役</summary>
    /// <param name="behavior">計画と実行の制御から変異の実行の結果への対応</param>
    /// <param name="identity">対象の再利用の同一性(不在ならこの環境の同一性)</param>
    /// <returns>この環境を出力先とする代役</returns>
    public FakePipeline Pipeline(
        Func<IReadOnlyList<MutantPlan>, ExecutionControl, OrchestrationResult> behavior,
        ReuseIdentity? identity = null
    ) =>
        new(TargetName)
        {
            Mutants = Mutants,
            Baseline = Baseline,
            OnControlled = behavior,
            Snapshots = new Snapshots(),
            OutputDirectory = directory,
            Identity = identity ?? Identity,
        };

    /// <summary>未判定の三件目までを置いた保存の内容に使う未判定</summary>
    public static MutantVerdict Pending => new MutantVerdict.Unjudged(new UnjudgedCause.NotRun());

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(directory, recursive: true);

    /// <summary>連番と置換だけが違う同じ範囲の変異</summary>
    private Mutant Mutant(int id, string replacement) =>
        new(
            new MutantId(id),
            "BinaryOperatorMutator",
            SourcePath,
            new SourceSpan(1, 30, 1, 35),
            "a + b",
            replacement,
            false
        );
}
