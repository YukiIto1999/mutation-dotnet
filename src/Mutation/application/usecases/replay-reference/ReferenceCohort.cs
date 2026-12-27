using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>候補群の一件の、共有の入力に足す選択と報告の置き場</summary>
/// <param name="Key">実行する単体変異の鍵</param>
/// <param name="Document">変異を当てる元の文書の絶対 path</param>
/// <param name="OperatorName">変異を作った演算子の名前</param>
/// <param name="Output">判定の報告を書く出力 directory</param>
/// <param name="DiagnosticOutput">報告が参照しない中間物の置き場。不在なら出力 directory の下</param>
internal sealed record CohortMember(
    string Key,
    string Document,
    string OperatorName,
    string Output,
    string? DiagnosticOutput
);

/// <summary>候補群が共有する、元の build の全テストの新規 process での実行</summary>
/// <param name="Run">元の build の全テストの実行</param>
/// <param name="Problem">判定の基準に使えない理由。使えるなら不在</param>
/// <param name="RosterPositions">元の名簿が一対一に一致した場合の、結果の識別子から元の名簿の位置への対応</param>
internal sealed record CohortOriginal(
    NativeTestRun Run,
    ReferenceVerdict.Unjudged? Problem,
    IReadOnlyDictionary<string, int>? RosterPositions
);

/// <summary>集約走行で、同じ対象の単体ソース候補群が共有する元の build、候補の選択、元の全テストの実行</summary>
/// <remarks>
/// 原本はこの候補群のために一度だけ写した不変の複写で、各変異は同じ絶対 path の作業領域で build する。
/// 破棄で作業 directory だけを消す。元の build の binlog と TRX は操作の出力先にあり、全変異の判定の根拠として残す
/// </remarks>
/// <param name="workspaces">作業 directory を消す port</param>
/// <param name="request">共有する元の build とテストの入力</param>
/// <param name="layout">候補群が所有する作業領域の配置</param>
/// <param name="projects">作業領域での対象とテストの project</param>
/// <param name="build">元の build の成果</param>
/// <param name="selected">候補群と同じ順の、元の build の compile から選んだ候補か選択の失敗</param>
/// <param name="original">元の全テストの実行。選べた候補が無ければ不在</param>
internal sealed class ReferenceCohort(
    IReferenceWorkspaces workspaces,
    ReferenceRequest request,
    ReferenceLayout layout,
    TargetProjects projects,
    ReferenceBuild build,
    IReadOnlyList<Result<ReferenceMutant, ReferenceFailure>> selected,
    CohortOriginal? original
) : IDisposable
{
    /// <summary>候補群と同じ順の、元の build の compile から選んだ候補か選択の失敗</summary>
    public IReadOnlyList<Result<ReferenceMutant, ReferenceFailure>> Selected { get; } = selected;

    /// <summary>元の全テストの実行。選べた候補が無ければ不在</summary>
    public CohortOriginal? Original { get; } = original;

    /// <summary>共有する元の build を対照にした、一件の変異の判定の文脈</summary>
    /// <param name="member">報告の置き場を持つ候補群の一件</param>
    /// <param name="mutant">選んだ候補</param>
    /// <returns>共有の入力の出力先だけを変異ごとに置き換えた文脈</returns>
    public ReferenceTrial Trial(CohortMember member, ReferenceMutant mutant) =>
        new(
            request with
            {
                Output = member.Output,
                DiagnosticOutput = member.DiagnosticOutput,
            },
            layout,
            projects,
            mutant,
            build.Launch,
            build.BinlogPath
        );

    /// <summary>作業 directory の除去</summary>
    public void Dispose() => workspaces.Remove(layout);
}
