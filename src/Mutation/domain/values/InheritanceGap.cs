namespace Mutation.Domain;

/// <summary>前回の保存から判定を一件も継承できない理由</summary>
public enum InheritanceGap
{
    /// <summary>出力先に、この版の engine が読める保存がない</summary>
    NoSave,

    /// <summary>前回か今回の入力に読めないものがあり、一致を示せない</summary>
    Unverifiable,

    /// <summary>engine、runtime、環境変数、作業 directory、設定という、全対象で共通の入力が違う</summary>
    RunInputs,

    /// <summary>対象かテストのソース、参照、build の出力が違う</summary>
    TargetInputs,
}
