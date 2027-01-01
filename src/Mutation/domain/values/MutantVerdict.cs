using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>変異一件に対する検査の確定結果</summary>
[Closed]
public abstract record MutantVerdict
{
    /// <summary>列挙した派生以外の結果を塞ぐ基底の構築</summary>
    private MutantVerdict() { }

    /// <summary>テストが検出しなかった結果かを示す値(生存と被覆なしだけが真)</summary>
    public virtual bool IsUndetected => false;

    /// <summary>テストの失敗により検出された結果</summary>
    /// <param name="KillerTest">検出したテストの識別子(識別子を持たない名簿では表示名)</param>
    public sealed record Killed(string KillerTest) : MutantVerdict
    {
        /// <summary>
        /// 検出したテストの表示名
        /// 変異で増えて元の名簿に無いテストだけが持つ表示名
        /// </summary>
        public string? KillerName { get; init; }
    }

    /// <summary>被覆する全テストが成功し検出されなかった結果</summary>
    public sealed record Survived : MutantVerdict
    {
        /// <inheritdoc />
        public override bool IsUndetected => true;
    }

    /// <summary>実行時間か常駐メモリの上限の超過により検出扱いとなった結果</summary>
    /// <param name="Detail">常駐メモリの上限を超えたときの記述(実行時間の超過なら不在)</param>
    public sealed record TimedOut(string? Detail = null) : MutantVerdict;

    /// <summary>どのテストにも被覆されず実行されなかった結果</summary>
    public sealed record NoCoverage : MutantVerdict
    {
        /// <inheritdoc />
        public override bool IsUndetected => true;
    }

    /// <summary>変異を入れた source の build が失敗した結果</summary>
    /// <param name="Detail">
    /// build を失敗させた診断か段階
    /// 保存した報告から復元した結果のように診断か段階が残っていなければ不在
    /// </param>
    public sealed record CompileError(string? Detail = null) : MutantVerdict;

    /// <summary>指定により検査対象から外された結果(score の母数の対象外)</summary>
    public sealed record Ignored : MutantVerdict;

    /// <summary>
    /// 判定を確定できなかった結果
    /// 検出にも未検出にも数えず score の母数に入れない結果
    /// </summary>
    /// <param name="Cause">確定できなかった理由</param>
    public sealed record Unjudged(UnjudgedCause Cause) : MutantVerdict;
}
