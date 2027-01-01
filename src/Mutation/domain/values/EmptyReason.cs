using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>
/// 対象が変異を一件も持たない理由
/// 0 件は検査の成功を示さないので理由と組でだけ報告
/// </summary>
[Closed]
public abstract record EmptyReason
{
    /// <summary>列挙した派生以外の理由を塞ぐ基底の構築</summary>
    private EmptyReason() { }

    /// <summary>報告に書く理由の名前</summary>
    public abstract string Name { get; }

    /// <summary>build の前に一件も作らないと決まって対象を build しなかった場合</summary>
    /// <param name="Reason">build しなかった理由</param>
    public sealed record NotBuilt(UnbuiltReason Reason) : EmptyReason
    {
        /// <inheritdoc />
        public override string Name => Reason.Name;
    }

    /// <summary>`--since` の基点からの変更が対象の入力に届かない場合</summary>
    public sealed record NoImpact : EmptyReason
    {
        /// <inheritdoc />
        public override string Name => "no-impact";
    }

    /// <summary>変更行の部分集合の走行で変異できる箇所が変更行に重ならない場合</summary>
    public sealed record NoMutantOnChangedLines : EmptyReason
    {
        /// <inheritdoc />
        public override string Name => "no-mutant-on-changed-lines";
    }

    /// <summary>`--mutate`・`--ignore-operators`・`--ignore-methods` を適用した対象の範囲に変異できる箇所がない場合</summary>
    public sealed record NoMutableCode : EmptyReason
    {
        /// <inheritdoc />
        public override string Name => "no-mutable-code";
    }
}
