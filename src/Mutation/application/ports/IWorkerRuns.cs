using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>worker 群での基準実行と変異計画の実行を担う port</summary>
public interface IWorkerRuns
{
    /// <summary>この port が worker を起動する host</summary>
    /// <remarks>走行は一度だけ読み、再利用の同一性の捕捉と、起動情報の両方へ同じ値を渡す。読むたびに変わらない値</remarks>
    WorkerHost Host { get; }

    /// <summary>元の実行体でテストを実行せずに発見した名簿。native 対照でテストが黙って省略されるのを検出する</summary>
    Task<Result<DiscoveredRoster, PipelineFailure>> DiscoverOriginalAsync(
        WorkerLaunchPlan launch,
        CancellationToken cancellation
    );

    /// <summary>元の成果物の対照と、変異 assembly を使う場合の不活性対照</summary>
    /// <param name="launch">worker の起動情報。Original は単体ソースだけの対象で元の名簿を観測する指定</param>
    /// <param name="concurrency">同時に走らせる worker 数</param>
    /// <param name="mode">strict では fixture を分割しない対照。review では選択に使うテストごとの被覆観測</param>
    /// <param name="walk">strict で証明付き共有実行の根拠になる直列の対照も観測するか。検出行列を求める走行では使わないので観測しない</param>
    /// <param name="cancellation">取り消しの要求。要求を受けたら worker を止める</param>
    /// <returns>成功なら基準実行の観測、失敗なら理由。取り消しで止めた場合も失敗</returns>
    Task<Result<BaselineProfile, PipelineFailure>> ObserveAsync(
        WorkerLaunchPlan launch,
        int concurrency,
        VerificationMode mode,
        bool walk,
        CancellationToken cancellation
    );

    /// <summary>テスト出力の一式を、元の成果物の対照と同じ形の新規 worker で、そこで発見した全テストを一括して一度走らせる</summary>
    /// <remarks>
    /// 単体の source の変異 assembly を差し替えたテスト出力の写しで使う。切替コードの無い assembly として読み込み、
    /// 発見した全テストを一度ずつ実行した結果を、新規 process での native 実行と同じ記録の形で返す。
    /// 変異はテストの識別子や件数を変え得るので、元の名簿は求めない
    /// </remarks>
    /// <param name="launch">テスト出力の写しを指す起動情報</param>
    /// <param name="budgetMs">実行時間予算。応答はこれに標準の猶予を足した上限まで待つ</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>終わり方とテストごとの結果</returns>
    Task<NativeTestRun> RunSuiteAsync(
        WorkerLaunchPlan launch,
        double budgetMs,
        CancellationToken cancellation
    );

    /// <summary>変異計画の実行と判定の集計</summary>
    /// <remarks>取り消しの要求を受けたら、実行中の変異は結果を採らず、残りの変異には取りかからない。計画した全変異の判定を、確定できなかったものは未判定で返す</remarks>
    /// <param name="launch">worker の起動情報</param>
    /// <param name="baseline">基準実行の観測。連番順の名簿と、証明付き共有実行の根拠になる直列の対照</param>
    /// <param name="plans">実行する変異計画の列</param>
    /// <param name="concurrency">同時に走らせる worker 数</param>
    /// <param name="detectionMatrix">変異ごとに全テストを実行し検出行列の行を残すか</param>
    /// <param name="progress">進行を伝える通知先</param>
    /// <param name="control">実行に添える通知先と取り消しの要求</param>
    /// <returns>この呼び出し分の判定と記録</returns>
    Task<OrchestrationResult> ExecuteAsync(
        WorkerLaunchPlan launch,
        BaselineProfile baseline,
        IReadOnlyList<MutantPlan> plans,
        int concurrency,
        bool detectionMatrix,
        Action<RunProgress> progress,
        ExecutionControl control
    );
}

/// <summary>変異計画の実行に添える制御</summary>
/// <param name="Settled">判定が確定するたびに呼ぶ通知先。判定を確定できなかった変異では呼ばない</param>
/// <param name="Cancellation">取り消しの要求</param>
public sealed record ExecutionControl(
    Action<MutantId, MutantVerdict> Settled,
    CancellationToken Cancellation
)
{
    /// <summary>通知も取り消しも求めない制御</summary>
    public static ExecutionControl None { get; } = new((_, _) => { }, CancellationToken.None);
}
