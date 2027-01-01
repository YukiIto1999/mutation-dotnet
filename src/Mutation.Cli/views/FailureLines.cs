using Mutation.Domain;

namespace Mutation.Cli;

/// <summary>想定内の失敗から端末へ出す説明への変換</summary>
public static class FailureLines
{
    /// <summary>置き換わった入力の path を一つの説明に並べる件数の上限</summary>
    private const int MaxListedPaths = 3;

    /// <summary>一つの失敗を人が読む説明に変換する処理</summary>
    /// <param name="failure">実行を中断した想定内の失敗</param>
    /// <returns>端末へ出す説明</returns>
    public static string Describe(PipelineFailure failure) =>
        failure switch
        {
            PipelineFailure.SolutionUnresolved solution =>
                $"{solution.SolutionPath} から対象を決められない: {solution.Reason}",
            PipelineFailure.ProjectUnevaluated project =>
                $"{project.ProjectPath} を MSBuild で評価できない:\n{project.Detail}",
            PipelineFailure.BuildFailed failed => $"dotnet build が失敗した:\n{failed.Detail}",
            PipelineFailure.BuildRecordUnreadable unreadable =>
                $"build の記録 {unreadable.BinlogPath} を使えない: {unreadable.Reason}",
            PipelineFailure.CompilerArgumentsNotFound notFound =>
                $"テスト project の build が {notFound.ProjectPath} を compile していない。テスト project がこの project を参照しているかを確かめる",
            PipelineFailure.TargetFrameworkUnresolved unresolved => Framework(unresolved),
            PipelineFailure.CompilationUnresolved compilation =>
                $"{compilation.ProjectPath} の compile を一つに決められない: {compilation.Reason}",
            PipelineFailure.TargetsConflict conflict =>
                $"対象の指定が一回の走行として成り立たない: {conflict.Reason}",
            PipelineFailure.CompileFailed compileFailed =>
                $"変異コンパイルが失敗した:\n{compileFailed.Diagnostics}",
            PipelineFailure.WorkerFailed workerFailed =>
                $"テスト worker が失敗した: {workerFailed.Reason}",
            PipelineFailure.NativeBaselineFailed native =>
                $"配備済みの元のテストの native 実行を基準に使えない: {native.Reason}",
            PipelineFailure.SinceUnavailable since =>
                $"--since の差分を解決できない: {since.Reason}",
            PipelineFailure.NoTestsFound noTests =>
                $"{noTests.TestAssembly} からテストが見つからない",
            PipelineFailure.ReportUnreadable unreadable =>
                $"{unreadable.ReportPath} を変異検査の報告として読めない: {unreadable.Reason}",
            PipelineFailure.InputsChanged changed =>
                $"走行の間に入力の内容が置き換わり、結果がどの版のものか決められない: {Listed(changed.Paths)}。入力の変更を終えてから `run` をやり直す",
            PipelineFailure.Interrupted => "取り消しを受けて止まった",
            PipelineFailure.OutputUnavailable output =>
                $"出力先 {output.Directory} を占有できない: {output.Reason} 同じ出力先を使う走行の終わりを待つか、`--output` で別の出力先を指定する",
            PipelineFailure.ContinuationUnavailable unavailable =>
                $"走行の再開記録を使用できません: {unavailable.Reason}",
            PipelineFailure.UnjudgedOnChangedLines unjudged => Unjudged(unjudged),
            PipelineFailure.ReportOfFailedRun failedRun =>
                $"{failedRun.ReportPath} は判定に至らなかった対象を残して失敗した走行の報告で、変わった行の合否の根拠にならない{Targets(failedRun.Targets)}。失敗の原因を直して `run` をやり直す",
            PipelineFailure.ReportOfInterruptedRun interruptedRun =>
                $"{interruptedRun.ReportPath} は取り消しを受けて止まった走行の報告で、変わった行の合否の根拠にならない{Targets(interruptedRun.Targets)}。再開記録があれば同じ引数に `--resume TOKEN` を指定し、なければ `run` をやり直す",
        };

    /// <summary>file の列を先頭の数件と残りの件数で記述する処理</summary>
    /// <param name="paths">file の絶対 path</param>
    /// <returns>一行に収まる列挙</returns>
    internal static string Listed(IReadOnlyList<string> paths)
    {
        var named = string.Join(", ", paths.Take(MaxListedPaths));
        return paths.Count <= MaxListedPaths
            ? named
            : $"{named} ほか {paths.Count - MaxListedPaths} 件";
    }

    /// <summary>
    /// 変わった行の判定を確定できなかった失敗の説明
    /// 未分析の影響範囲があれば判定がその範囲を含まないことも添えた説明
    /// </summary>
    private static string Unjudged(PipelineFailure.UnjudgedOnChangedLines unjudged)
    {
        var headline =
            $"変わった行の変異 {unjudged.Count} 件の判定が確定しておらず、未検出の有無を決められない(途中で止まった走行か、競合で遅れた timeout か、test runner の失敗の報告)";
        return unjudged.Unanalysed.Count == 0
            ? headline
            : $"{headline}\n{ChangedLineSummary.OmittedImpact(unjudged.Unanalysed)}";
    }

    /// <summary>
    /// テスト project の target framework を決められなかった失敗の説明
    /// 評価した target framework と選び方を添えた説明
    /// </summary>
    private static string Framework(PipelineFailure.TargetFrameworkUnresolved unresolved)
    {
        var built =
            unresolved.Built.Count == 0
                ? "target framework を読み取れない"
                : $"評価した target framework: {string.Join(", ", unresolved.Built)}";
        return unresolved.Requested is { } requested
            ? $"{unresolved.TestProjectPath} は --framework {requested} を持たない({built})"
            : $"{unresolved.TestProjectPath} は複数の target framework を持つ。--framework で選ぶ({built})";
    }

    /// <summary>根拠にならない報告の走行で判定に至らなかった対象の添え書き(対象がなければ空)</summary>
    private static string Targets(IReadOnlyList<string> targets) =>
        targets.Count == 0 ? "" : $"(判定に至らなかった対象: {string.Join(", ", targets)})";
}
