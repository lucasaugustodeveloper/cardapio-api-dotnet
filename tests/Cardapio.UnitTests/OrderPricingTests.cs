using Cardapio.Domain;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class OrderPricingTests
{
    [Fact]
    public void TryCalculate_returns_line_snapshots_and_subtotal_for_valid_items()
    {
        var items = new[]
        {
            new OrderLinePriceInput(Price(125), 2),
            new OrderLinePriceInput(Price(250), 3)
        };

        var success = OrderPricing.TryCalculate(items, out var totals);

        Assert.True(success);
        Assert.Equal(1000, totals.SubtotalCents);
        Assert.Equal(1000, totals.TotalCents);
        Assert.Equal(new[] { 250, 750 }, totals.Items.Select(item => item.LineTotalCents));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2147483647, 1, 2147483647)]
    public void TryCalculate_accepts_inclusive_price_and_quantity_boundaries(int unitCents, int quantity, int expected)
    {
        var success = OrderPricing.TryCalculate([new OrderLinePriceInput(Price(unitCents), quantity)], out var totals);

        Assert.True(success);
        Assert.Equal(expected, totals.SubtotalCents);
        Assert.Equal(expected, Assert.Single(totals.Items).LineTotalCents);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 100)]
    [InlineData(2147483647, 2)]
    public void TryCalculate_rejects_invalid_or_overflowing_line(int unitCents, int quantity)
    {
        var price = unitCents > 0 && PriceCents.TryCreate(unitCents, out var value) ? value : default;

        var success = OrderPricing.TryCalculate([new OrderLinePriceInput(price, quantity)], out var totals);

        Assert.False(success);
        Assert.Equal(default, totals);
    }

    [Fact]
    public void TryCalculate_rejects_a_total_that_overflows_after_summing_valid_lines()
    {
        var items = new[]
        {
            new OrderLinePriceInput(Price(1_500_000_000), 1),
            new OrderLinePriceInput(Price(647_483_648), 1)
        };

        var success = OrderPricing.TryCalculate(items, out var totals);

        Assert.False(success);
        Assert.Equal(default, totals);
    }

    [Fact]
    public void TryCalculate_rejects_empty_null_and_more_than_fifty_items()
    {
        Assert.False(OrderPricing.TryCalculate([], out _));
        Assert.False(OrderPricing.TryCalculate(null, out _));
        Assert.False(OrderPricing.TryCalculate(
            Enumerable.Repeat(new OrderLinePriceInput(Price(1), 1), 51).ToArray(), out _));
    }

    private static PriceCents Price(int cents)
    {
        Assert.True(PriceCents.TryCreate(cents, out var price));
        return price;
    }
}
