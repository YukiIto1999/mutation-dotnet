using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>実行を継続できない想定内の失敗</summary>
[Closed]
public abstract record PipelineFailure
{
    /// <summary>列挙した派生以外の失敗を塞ぐ基底の構築</summary>
    private PipelineFailure() { }

    /// <summary>solution から対象とテストの project の組を求められなかった場合</summary>
    /// <param name="SolutionPath">solution の絶対 path</param>
    /// <param name="Reason">求められなかった理由</param>
    public sealed record SolutionUnresolved(string SolutionPath, string Reason) : PipelineFailure;

    /// <summary>project を MSBuild で評価できなかった場合</summary>
    /// <param name="ProjectPath">project の絶対 path</param>
    /// <param name="Detail">MSBuild の出力の末尾</param>
    public sealed record ProjectUnevaluated(string ProjectPath, string Detail) : PipelineFailure;

    /// <summary>対象の初回 build の失敗</summary>
    /// <param name="Detail">build 出力の末尾</param>
    public sealed record BuildFailed(string Detail) : PipelineFailure;

    /// <summary>成功した build の binlog を build の記録として使えなかった場合</summary>
    /// <param name="BinlogPath">読もうとした binlog の path</param>
    /// <param name="Reason">使えなかった理由</param>
    public sealed record BuildRecordUnreadable(string BinlogPath, string Reason) : PipelineFailure;

    /// <summary>必要な project を build が一度も compile しなかった場合</summary>
    /// <param name="ProjectPath">compile の記録が無い project の path</param>
    public sealed record CompilerArgumentsNotFound(string ProjectPath) : PipelineFailure;

    /// <summary>テスト project の target framework を一つに決められなかった場合</summary>
    /// <param name="TestProjectPath">テスト project の絶対 path</param>
    /// <param name="Requested">
    /// 指定された target framework
    /// 不在なら指定はなくテスト project の target framework は複数
    /// </param>
    /// <param name="Built">テスト project を評価した target framework の列(読み取れなければ空)</param>
    public sealed record TargetFrameworkUnresolved(
        string TestProjectPath,
        string? Requested,
        IReadOnlyList<string> Built
    ) : PipelineFailure;

    /// <summary>binlog の compiler 呼出しから対象一件に使う compile か出力を一つに決められなかった失敗</summary>
    /// <param name="ProjectPath">決められなかった project の絶対 path</param>
    /// <param name="Reason">決められなかった理由</param>
    public sealed record CompilationUnresolved(string ProjectPath, string Reason) : PipelineFailure;

    /// <summary>対象の指定の組み合わせが一回の走行として成り立たない失敗</summary>
    /// <param name="Reason">成り立たない理由</param>
    public sealed record TargetsConflict(string Reason) : PipelineFailure;

    /// <summary>rollback を尽くしたにもかかわらず生じた schemata 込みの再コンパイルの失敗</summary>
    /// <param name="Diagnostics">残った compile error の説明</param>
    public sealed record CompileFailed(string Diagnostics) : PipelineFailure;

    /// <summary>テスト worker が起動しなかったか応答しなかった失敗</summary>
    /// <param name="Reason">worker の失敗内容</param>
    public sealed record WorkerFailed(string Reason) : PipelineFailure;

    /// <summary>切替 DLL を使わない対象で配備済みのテスト実行体の native 実行が全件成功の元の名簿にならなかった失敗</summary>
    /// <param name="Reason">基準に使えない理由と残した TRX の path</param>
    public sealed record NativeBaselineFailed(string Reason) : PipelineFailure;

    /// <summary>差分運用の基点から変更ファイルを解決できなかった失敗</summary>
    /// <param name="Reason">git の失敗内容</param>
    public sealed record SinceUnavailable(string Reason) : PipelineFailure;

    /// <summary>対象のテストが一件も見つからなかった失敗</summary>
    /// <param name="TestAssembly">探したテスト assembly の path</param>
    public sealed record NoTestsFound(string TestAssembly) : PipelineFailure;

    /// <summary>変異検査の報告を読めなかった失敗</summary>
    /// <param name="ReportPath">読もうとした報告の path</param>
    /// <param name="Reason">読めなかった理由</param>
    public sealed record ReportUnreadable(string ReportPath, string Reason) : PipelineFailure;

    /// <summary>走行が前提にした入力の内容が判定を始める前に置き換わった失敗</summary>
    /// <param name="Paths">内容が置き換わったか読めなくなった file の絶対 path</param>
    public sealed record InputsChanged(IReadOnlyList<string> Paths) : PipelineFailure;

    /// <summary>取り消しを受けて止まったためにこの対象が判定に至らなかった失敗</summary>
    public sealed record Interrupted : PipelineFailure;

    /// <summary>出力先をこの走行だけのものにできなかった失敗(別の走行が使用中か書き込み不可)</summary>
    /// <param name="Directory">占有しようとした出力先の path</param>
    /// <param name="Reason">占有できなかった理由</param>
    public sealed record OutputUnavailable(string Directory, string Reason) : PipelineFailure;

    /// <summary>指定した走行の再開記録を確定できなかったか照合できなかった失敗</summary>
    /// <param name="Reason">利用者が区別できる拒否理由</param>
    public sealed record ContinuationUnavailable(string Reason) : PipelineFailure;

    /// <summary>変わった行に重なる変異に判定を確定できなかったものがあり変わった行の合否を決められなかった失敗</summary>
    /// <param name="Count">判定を確定できなかった変異の件数</param>
    /// <param name="Unanalysed">
    /// 変更行の選別が未分析として残した影響の関係と件数
    /// 合否を決められなくてもこれらが判定に含まれない点は不変
    /// </param>
    public sealed record UnjudgedOnChangedLines(int Count, IReadOnlyList<string> Unanalysed)
        : PipelineFailure;

    /// <summary>報告を書いた走行が判定に至らなかった対象を残して失敗したためにその報告を変わった行の合否の根拠にできない状態</summary>
    /// <param name="ReportPath">読んだ報告の path</param>
    /// <param name="Targets">失敗で判定に至らなかった対象の名前</param>
    public sealed record ReportOfFailedRun(string ReportPath, IReadOnlyList<string> Targets)
        : PipelineFailure;

    /// <summary>報告を書いた走行が取り消しを受けて止まったためにその報告を変わった行の合否の根拠にできない状態</summary>
    /// <param name="ReportPath">読んだ報告の path</param>
    /// <param name="Targets">取り消しで判定に至らなかった対象の名前</param>
    public sealed record ReportOfInterruptedRun(string ReportPath, IReadOnlyList<string> Targets)
        : PipelineFailure;
}
