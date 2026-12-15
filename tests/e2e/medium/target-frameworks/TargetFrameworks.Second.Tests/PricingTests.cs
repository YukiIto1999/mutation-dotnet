using TargetFrameworks.Target;
using Xunit;

namespace TargetFrameworks.Second.Tests;

public sealed class PricingTests
{
    [Fact]
    public void Total_of_one_item_keeps_its_price() => Assert.Equal(1, Pricing.Total(1, 1));
}
