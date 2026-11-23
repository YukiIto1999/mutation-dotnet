using TargetFrameworks.Target;
using Xunit;

namespace TargetFrameworks.Target.Tests;

/// <summary>target framework ごとに数が違う Pricing の検査</summary>
public sealed class PricingTests
{
    [Fact]
    public void Total_multiplies() => Assert.Equal(6, Pricing.Total(2, 3));

#if NET10_0_OR_GREATER
    [Fact]
    public void Discount_applies_above_100() => Assert.Equal(110, Pricing.Discounted(120));

    [Fact]
    public void Discount_skips_small_totals() => Assert.Equal(100, Pricing.Discounted(100));
#endif
}
