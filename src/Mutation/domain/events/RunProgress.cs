using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>実行中の進行を伝える出来事</summary>
[Closed]
public abstract record RunProgress
{
    /// <summary>列挙した派生以外の出来事を塞ぐ基底の構築</summary>
    private RunProgress() { }

    /// <summary>対象の build の終了</summary>
    /// <param name="Ms">build の所要時間</param>
    public sealed record BuildCompleted(double Ms) : RunProgress;

    /// <summary>走行の再開記録を確定した試行の開始</summary>
    /// <param name="Token">同じ走行を再開する識別子</param>
    /// <param name="IsResume">前の試行からの明示的な再開かどうか</param>
    /// <param name="AttemptDirectory">今回の判定記録を置く directory</param>
    public sealed record CheckpointReady(string Token, bool IsResume, string AttemptDirectory)
        : RunProgress;

    /// <summary>対象一件の検査の開始</summary>
    /// <param name="Name">対象 project の名前</param>
    /// <param name="Index">何件目かを示す番号(1 起点)</param>
    /// <param name="Total">対象の総数</param>
    public sealed record TargetStarted(string Name, int Index, int Total) : RunProgress;

    /// <summary>対象一件の検査の中断(残る対象は継続)</summary>
    /// <param name="Name">対象 project の名前</param>
    /// <param name="Failure">中断の理由</param>
    public sealed record TargetAbandoned(string Name, PipelineFailure Failure) : RunProgress;

    /// <summary>保存と生成入力の完全一致による前回の変異と判定の再利用</summary>
    public sealed record SnapshotMatched : RunProgress;

    /// <summary>変異の生成とコンパイルの終了</summary>
    /// <param name="Mutants">生成した変異の件数</param>
    /// <param name="CompileErrors">rollback で無効化された変異の件数</param>
    /// <param name="MutateMs">候補収集の所要時間</param>
    /// <param name="CompileMs">コンパイルの所要時間</param>
    /// <param name="WeaveFailure">変異を一つの assembly に織り込めず全件を単体の source で判定する理由(織り込めたか織り込む変異が無ければ不在)</param>
    public sealed record MutantsGenerated(
        int Mutants,
        int CompileErrors,
        double MutateMs,
        double CompileMs,
        string? WeaveFailure = null
    ) : RunProgress;

    /// <summary>baseline 実行の終了</summary>
    /// <param name="Ms">baseline の所要時間</param>
    /// <param name="Tests">成功を観測したテストの件数</param>
    /// <param name="WalkAbsence">strict で直列の対照を使えず全変異を新規 process で検査する理由(使えた場合か試みていない場合は不在)</param>
    public sealed record BaselineCompleted(double Ms, int Tests, string? WalkAbsence = null)
        : RunProgress
    {
        /// <summary>trait の除外の条件に一致して名簿から除いたテストの件数</summary>
        public int ExcludedByTrait { get; init; }
    }

    /// <summary>実行計画の確定</summary>
    /// <param name="Planned">テスト実行にかける変異の件数</param>
    /// <param name="NoCoverage">被覆がなく即確定した変異の件数</param>
    /// <param name="ExcludedStatic">static 除外で対象外にした変異の件数</param>
    public sealed record ExecutionPlanned(int Planned, int NoCoverage, int ExcludedStatic)
        : RunProgress
    {
        /// <summary>この実行の後に単体の source で判定する候補の件数</summary>
        public int SourceCandidates { get; init; }
    }

    /// <summary>前回の保存からの判定の継承</summary>
    /// <param name="Count">継承した判定の件数</param>
    /// <param name="Gap">入力の同一性が一致せず一件も継承できなかった理由(一致していれば不在)</param>
    public sealed record VerdictsInherited(int Count, InheritanceGap? Gap) : RunProgress;

    /// <summary>継承した判定の一部を実行し直しての照合</summary>
    /// <param name="Audited">実行し直した変異の件数</param>
    /// <param name="Mismatched">継承した判定と食い違った件数(一件でもあれば継承をやめて全件を実行)</param>
    public sealed record InheritanceAudited(int Audited, int Mismatched) : RunProgress;

    /// <summary>新規 process で判定を確かめ直したことを示す通知</summary>
    /// <param name="Rechecked">判定し直した変異の件数</param>
    /// <param name="Unstable">判定が揺れて未判定にした件数</param>
    public sealed record VerdictsRechecked(int Rechecked, int Unstable) : RunProgress;

    /// <summary>変異のテスト実行の開始</summary>
    /// <param name="SharedCount">共有ホストで実行する変異の件数</param>
    /// <param name="IsolatedCount">隔離 process で実行する変異の件数</param>
    /// <param name="Lanes">同時に走らせる lane 数</param>
    public sealed record ExecutionStarted(int SharedCount, int IsolatedCount, int Lanes)
        : RunProgress;

    /// <summary>直列の対照の順をたどる証明付き共有実行のここまでの進捗</summary>
    /// <param name="Percent">たどる仕事の見積もりのうち終えた割合(百分率)</param>
    public sealed record WalkAdvanced(int Percent) : RunProgress;

    /// <summary>証明付き共有実行が終わり証明できない変異を新規 process での検査に回した旨の通知</summary>
    /// <param name="Reasons">証明できなかった理由ごとの件数(多い順)</param>
    public sealed record WalkIsolated(IReadOnlyList<(string Reason, int Count)> Reasons)
        : RunProgress;

    /// <summary>単体の source で判定する候補の振り分けが決まり差し替えでの判定が終わった旨の通知</summary>
    /// <param name="Candidates">候補の件数</param>
    /// <param name="Rejected">compiler の検査器が拒否し compile error と確定した件数</param>
    /// <param name="Swapped">配備済みのテスト出力の対象 assembly の差し替えで判定した件数</param>
    /// <param name="Rebuilt">増分 build で判定する候補について差し替えなかった理由ごとの件数</param>
    public sealed record SourceRouted(
        int Candidates,
        int Rejected,
        int Swapped,
        IReadOnlyList<(string Reason, int Count)> Rebuilt
    ) : RunProgress;

    /// <summary>compiler の検査器で調べ終えた単体の source の候補の増加</summary>
    /// <param name="Done">調べ終えた候補の件数</param>
    /// <param name="Total">検査器に渡した候補の件数</param>
    public sealed record SourceProbed(int Done, int Total) : RunProgress;

    /// <summary>配備済みのテスト出力の対象 assembly の差し替えで判定した候補の増加</summary>
    /// <param name="Done">判定を終えた候補の件数</param>
    /// <param name="Total">差し替えで判定する候補の件数</param>
    public sealed record SourceSwapped(int Done, int Total) : RunProgress;

    /// <summary>作業領域の増分 build で判定した候補の増加</summary>
    /// <param name="Done">判定を終えた候補の件数</param>
    /// <param name="Total">増分 build で判定する候補の件数</param>
    public sealed record SourceRebuilt(int Done, int Total) : RunProgress;

    /// <summary>判定の確定の進捗</summary>
    /// <param name="Done">確定した変異の件数</param>
    /// <param name="Total">実行対象の変異の総数</param>
    public sealed record VerdictProgress(int Done, int Total) : RunProgress;
}
