using Mutation.Domain;

namespace Mutation.Cli;

/// <summary>進行の出来事から端末へ出す一行への変換</summary>
public static class ProgressLines
{
    /// <summary>一つの出来事を人が読む一行に変換する処理</summary>
    /// <param name="progress">実行中に起きた出来事</param>
    /// <returns>端末へ出す一行</returns>
    public static string Describe(RunProgress progress) =>
        progress switch
        {
            RunProgress.BuildCompleted build => $"build 完了 {build.Ms:F0}ms",
            RunProgress.CheckpointReady checkpoint => Checkpoint(checkpoint),
            RunProgress.TargetStarted target => $"[{target.Index}/{target.Total}] {target.Name}",
            RunProgress.TargetAbandoned abandoned =>
                $"[中断] {abandoned.Name}: {FailureLines.Describe(abandoned.Failure)}",
            RunProgress.SnapshotMatched =>
                "前回の保存と生成入力が完全一致。変異と判定を前回から再利用",
            RunProgress.MutantsGenerated generated => Generated(generated),
            RunProgress.BaselineCompleted baseline => Baseline(baseline),
            RunProgress.ExecutionPlanned planned => Planned(planned),
            RunProgress.VerdictsInherited inherited => Inherited(inherited),
            RunProgress.InheritanceAudited audited => audited.Mismatched == 0
                ? $"継承した判定のうち {audited.Audited} 件を実行し直して一致を確認"
                : $"継承した判定のうち {audited.Audited} 件を実行し直し {audited.Mismatched} 件が食い違ったので、継承をやめて全件を実行",
            RunProgress.VerdictsRechecked rechecked =>
                $"{rechecked.Rechecked} 件を逆順の全名簿で判定し直し、揺れた {rechecked.Unstable} 件を未判定にした",
            RunProgress.ExecutionStarted started =>
                $"共有ホスト {started.SharedCount} 件 / 隔離 process {started.IsolatedCount} 件を {started.Lanes} lane で実行",
            RunProgress.WalkAdvanced walk => $"  直列の順を約 {walk.Percent}% までたどった",
            RunProgress.WalkIsolated walk => Isolated(walk),
            RunProgress.SourceRouted routed => Routed(routed),
            RunProgress.SourceProbed probed => $"  検査器 {probed.Done}/{probed.Total} 件検査",
            RunProgress.SourceSwapped swapped =>
                $"  差し替え {swapped.Done}/{swapped.Total} 件判定",
            RunProgress.SourceRebuilt rebuilt =>
                $"  増分 build {rebuilt.Done}/{rebuilt.Total} 件判定",
            RunProgress.VerdictProgress verdicts => $"  {verdicts.Done}/{verdicts.Total} 件判定",
        };

    /// <summary>再開記録の所在と再開したときに前の判定を継がないことの知らせ</summary>
    private static string Checkpoint(RunProgress.CheckpointReady checkpoint) =>
        $"checkpoint token: {checkpoint.Token}; attempt: {checkpoint.AttemptDirectory}"
        + (
            checkpoint.IsResume
                ? "\nresume: fresh-recheck — 外部状態の同一性を証明できないため、前の判定を継承せず全件を再判定します"
                : ""
        );

    /// <summary>作った変異の件数と織り込めなかったときの理由</summary>
    private static string Generated(RunProgress.MutantsGenerated generated) =>
        $"変異 {generated.Mutants} 件生成 (compile error {generated.CompileErrors} 件) "
        + $"mutate {generated.MutateMs:F0}ms compile {generated.CompileMs:F0}ms"
        + (
            generated.WeaveFailure is { } failure
                ? $"\n変異を一つの assembly に織り込めず、全件を単体の source で判定する: {failure}"
                : ""
        );

    /// <summary>原本の計測の時間と件数と直列の対照を使えないときの理由</summary>
    private static string Baseline(RunProgress.BaselineCompleted baseline) =>
        $"baseline 完了 {baseline.Ms:F0}ms テスト {baseline.Tests} 件"
        + (baseline.ExcludedByTrait > 0 ? $" (trait で {baseline.ExcludedByTrait} 件を除外)" : "")
        + (
            baseline.WalkAbsence is { } absence
                ? $"\n直列の対照を使えず全変異を新規 process で検査する: {absence}"
                : ""
        );

    /// <summary>実行する変異と実行せずに確定した変異の件数</summary>
    private static string Planned(RunProgress.ExecutionPlanned planned) =>
        $"実行対象 {planned.Planned} 件 (被覆なし {planned.NoCoverage} 件は即確定"
        + (planned.ExcludedStatic > 0 ? $"、static 除外 {planned.ExcludedStatic} 件" : "")
        + ")"
        + (
            planned.SourceCandidates > 0
                ? $"。続けて単体の source の候補 {planned.SourceCandidates} 件を判定する"
                : ""
        );

    /// <summary>前回の保存から継承した判定の件数か一件も継承できない理由</summary>
    private static string Inherited(RunProgress.VerdictsInherited inherited) =>
        inherited.Count > 0
            ? $"前回の保存から {inherited.Count} 件の判定を継承"
            : "前回の保存から継承できる判定はない: " + Reason(inherited.Gap);

    /// <summary>判定を一件も継承できない理由を利用者が直せる言葉で示す説明</summary>
    private static string Reason(InheritanceGap? gap) =>
        gap switch
        {
            null => "入力は前回と同じだが、今回実行する変異に、前回確定した判定がない",
            InheritanceGap.NoSave => "この出力先に、この版の engine が読める保存がない",
            InheritanceGap.SaveUnverified =>
                "前回の走行が入力を確かめられず、保存と今回の入力を照らせない",
            InheritanceGap.Unverifiable unverifiable =>
                $"入力が前回と同じことを確かめられない: {unverifiable.Input}",
            InheritanceGap.RunInputs =>
                "engine、.NET、環境変数、作業 directory、実行の設定のどれかが前回と違う",
            InheritanceGap.TargetInputs =>
                "対象かテストのソース、参照、build の出力のどれかが前回と違う",
        };

    /// <summary>新規 process へ回した変異の件数と理由ごとの内訳</summary>
    private static string Isolated(RunProgress.WalkIsolated walk) =>
        $"直列の順で判定を証明できず、新規 process で検査する変異 {walk.Reasons.Sum(entry => entry.Count)} 件"
        + string.Concat(walk.Reasons.Select(entry => $"\n理由 ({entry.Count} 件): {entry.Reason}"));

    /// <summary>単体の source で判定する候補について判定の経路ごとに示す件数と理由</summary>
    private static string Routed(RunProgress.SourceRouted routed) =>
        $"単体の source の候補 {routed.Candidates} 件: 検査器の拒否 {routed.Rejected} 件、差し替え {routed.Swapped} 件、"
        + $"増分 build {routed.Rebuilt.Sum(rebuilt => rebuilt.Count)} 件"
        + string.Concat(
            routed.Rebuilt.Select(rebuilt =>
                $"\n増分 build へ回した理由 ({rebuilt.Count} 件): {rebuilt.Reason}"
            )
        );
}
