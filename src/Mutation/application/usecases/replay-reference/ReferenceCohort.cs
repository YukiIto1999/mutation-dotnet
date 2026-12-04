using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Application;

/// <summary>集約走行で、同じ対象の単体ソース候補群が共有する元の build、候補の選択、元の全テストの実行、compiler の分岐</summary>
/// <remarks>
/// 原本はこの候補群のために一度だけ写した不変の複写で、各変異は同じ絶対 path の作業領域へ原本から写し直して build する。
/// 破棄で作業 directory だけを消す。元の build の binlog と TRX は操作の出力先にあり、全変異の判定の根拠として残す
/// </remarks>
internal sealed class ReferenceCohort : IDisposable
{
    /// <summary>作業 directory を消す port</summary>
    private readonly IReferenceWorkspaces workspaces;

    /// <summary>作業 directory を消し終えたか</summary>
    private bool disposed;

    /// <summary>元の build まで済んだ候補群の構築</summary>
    /// <param name="workspaces">作業 directory を消す port</param>
    /// <param name="request">共有する元の build とテストの入力</param>
    /// <param name="layout">候補群が所有する作業領域の配置</param>
    /// <param name="projects">作業領域での対象とテストの project</param>
    /// <param name="build">元の build の成果</param>
    /// <param name="members">変異ごとの入力</param>
    /// <param name="selected">members と同じ順の、元の build の compile から選んだ候補か選択の失敗</param>
    /// <param name="tests">元の build の全テストの実行。選べた候補が無ければ不在</param>
    internal ReferenceCohort(
        IReferenceWorkspaces workspaces,
        ReferenceRequest request,
        ReferenceLayout layout,
        TargetProjects projects,
        ReferenceBuild build,
        IReadOnlyList<ReferenceRequest> members,
        IReadOnlyList<Result<ReferenceMutant, ReferenceFailure>> selected,
        NativeTestRun? tests
    )
    {
        this.workspaces = workspaces;
        Request = request;
        Layout = layout;
        Projects = projects;
        Build = build;
        Members = members;
        Selected = selected;
        Tests = tests;
    }

    /// <summary>共有する元の build とテストの入力</summary>
    public ReferenceRequest Request { get; }

    /// <summary>候補群が所有する作業領域の配置</summary>
    public ReferenceLayout Layout { get; }

    /// <summary>作業領域での対象とテストの project</summary>
    public TargetProjects Projects { get; }

    /// <summary>元の build の成果。binlog は変異の build の失敗を帰属させる対照</summary>
    public ReferenceBuild Build { get; }

    /// <summary>変異ごとの入力</summary>
    public IReadOnlyList<ReferenceRequest> Members { get; }

    /// <summary>members と同じ順の、元の build の compile から選んだ候補か選択の失敗</summary>
    public IReadOnlyList<Result<ReferenceMutant, ReferenceFailure>> Selected { get; }

    /// <summary>元の build の全テストの新規 process での実行。選べた候補が無ければ不在</summary>
    public NativeTestRun? Tests { get; }

    /// <summary>元の出力を置き換える前に確定した基準実行の不一致</summary>
    public ReferenceVerdict.Unjudged? OriginalProblem { get; init; }

    /// <summary>共有する元の名簿で検証した TRX 識別子から元の名簿の位置への対応</summary>
    public IReadOnlyDictionary<string, int>? RosterPositions { get; init; }

    /// <summary>members と同じ順の compiler の分岐の結果。分岐しなかった変異は不在か範囲外</summary>
    public IReadOnlyList<CompilerBranch?> Branches { get; init; } = [];

    /// <summary>作業 directory の除去。保持を求めた入力では残す</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (!Request.KeepWorkspace)
        {
            workspaces.Remove(Layout);
        }
    }
}
