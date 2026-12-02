using Cardapio.Domain;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class AccountTotalJsonNumberTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0.01)]
    [InlineData(1234, 12.34)]
    public void TryCreate_converts_non_negative_cents_to_a_safe_json_amount(long cents, decimal expectedReais)
    {
        var success = AccountTotalJsonNumber.TryCreate(cents, out var reais);

        Assert.True(success);
        Assert.Equal(expectedReais, reais);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(9007199254740992)]
    public void TryCreate_rejects_negative_and_unsafe_json_totals(long cents)
    {
        var success = AccountTotalJsonNumber.TryCreate(cents, out var reais);

        Assert.False(success);
        Assert.Equal(default, reais);
    }
}
