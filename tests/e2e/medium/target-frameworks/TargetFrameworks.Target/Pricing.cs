namespace TargetFrameworks.Target;

/// <summary>target framework ごとに compile される範囲が違う計算</summary>
public static class Pricing
{
    /// <summary>単価と数量の積</summary>
    public static int Total(int price, int quantity) => price * quantity;

#if NET10_0_OR_GREATER
    /// <summary>100 を超える合計からの値引き。net10.0 の compile にだけある</summary>
    public static int Discounted(int total) => total > 100 ? total - 10 : total;
#endif
}
