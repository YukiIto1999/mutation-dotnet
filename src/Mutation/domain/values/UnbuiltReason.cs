using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>変異を一件も作らないと build の前に決まった対象を build しなかった理由</summary>
[Closed]
public abstract record UnbuiltReason
{
    /// <summary>列挙した派生以外の理由を塞ぐ基底の構築</summary>
    private UnbuiltReason() { }

    /// <summary>報告に書く理由の名前</summary>
    public abstract string Name { get; }

    /// <summary>消えていない変更 file のどれも対象の Compile item でも対象の置き場の下の `.cs` でもない場合(変更行の部分集合の走行時)</summary>
    public sealed record NoChangedSource : UnbuiltReason
    {
        /// <inheritdoc />
        public override string Name => "no-changed-source";
    }

    /// <summary>対象の Compile item のどれも `--mutate` の範囲に入らない場合</summary>
    public sealed record OutsideMutateScope : UnbuiltReason
    {
        /// <inheritdoc />
        public override string Name => "outside-mutate-scope";
    }
}
