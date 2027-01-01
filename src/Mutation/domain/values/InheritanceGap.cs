using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>前回の保存から判定を一件も継承できない理由</summary>
[Closed]
public abstract record InheritanceGap
{
    /// <summary>列挙した派生以外の理由を塞ぐ基底の構築</summary>
    private InheritanceGap() { }

    /// <summary>出力先にこの版の engine が読める保存がない状態</summary>
    public sealed record NoSave : InheritanceGap;

    /// <summary>前回の走行が入力を確かめられず保存に同一性がない状態</summary>
    public sealed record SaveUnverified : InheritanceGap;

    /// <summary>今回の入力に確かめられないものがあり一致を示せない状態</summary>
    /// <param name="Input">確かめられなかった入力</param>
    public sealed record Unverifiable(UnverifiedInput Input) : InheritanceGap;

    /// <summary>engine・runtime・環境変数・作業 directory・設定という全対象で共通の入力の違い</summary>
    public sealed record RunInputs : InheritanceGap;

    /// <summary>対象かテストのソース・参照・build の出力の違い</summary>
    public sealed record TargetInputs : InheritanceGap;
}
