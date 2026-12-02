using Cardapio.Domain;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PriceCentsTests
{
    [Theory]
    [InlineData(0.01, 1)]
    [InlineData(12.34, 1234)]
    [InlineData(21474836.47, int.MaxValue)]
    public void TryFromReais_accepts_positive_values_with_at_most_two_decimal_places(
        decimal reais,
        int expectedCents)
    {
        var success = PriceCents.TryFromReais(reais, out var price);

        Assert.True(success);
        Assert.Equal(expectedCents, price.Value);
        Assert.Equal(reais, price.ToReais());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(0.001)]
    [InlineData(21474836.48)]
    public void TryFromReais_rejects_non_positive_fractional_or_overflow_values(decimal reais)
    {
        var success = PriceCents.TryFromReais(reais, out var price);

        Assert.False(success);
        Assert.Equal(default, price);
    }

    [Fact]
    public void TryFromReais_rejects_decimal_maximum_without_overflowing()
    {
        var success = PriceCents.TryFromReais(decimal.MaxValue, out var price);

        Assert.False(success);
        Assert.Equal(default, price);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TryCreate_rejects_non_positive_cent_values(int cents)
    {
        var success = PriceCents.TryCreate(cents, out var price);

        Assert.False(success);
        Assert.Equal(default, price);
    }

    [Fact]
    public void TryCreate_accepts_the_maximum_supported_cent_value()
    {
        var success = PriceCents.TryCreate(int.MaxValue, out var price);

        Assert.True(success);
        Assert.Equal(int.MaxValue, price.Value);
    }
}
