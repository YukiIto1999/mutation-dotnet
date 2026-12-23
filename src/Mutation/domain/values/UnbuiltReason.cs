using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>build の前に、変異を一件も作らないと決まった対象を build しなかった理由</summary>
[Closed]
public abstract record UnbuiltReason
{
    /// <summary>列挙した派生以外の理由を塞ぐ基底の構築</summary>
    private UnbuiltReason()
    {
    }

    /// <summary>報告に書く理由の名前</summary>
    public abstract string Name { get; }

    /// <summary>変更行の部分集合の走行で、消えていない変更 file のどれも対象の Compile item でも、対象の置き場の下の `.cs` でもない</summary>
    public sealed record NoChangedSource : UnbuiltReason
    {
        /// <inheritdoc />
        public override string Name => "no-changed-source";
    }

    /// <summary>対象の Compile item のどれも `--mutate` の範囲に入らない</summary>
    public sealed record OutsideMutateScope : UnbuiltReason
    {
        /// <inheritdoc />
        public override string Name => "outside-mutate-scope";
    }
}
