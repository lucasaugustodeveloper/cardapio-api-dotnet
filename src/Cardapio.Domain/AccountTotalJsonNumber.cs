namespace Cardapio.Domain;

public static class AccountTotalJsonNumber
{
    private const long MaximumSafeInteger = 9_007_199_254_740_991;

    public static bool TryCreate(long totalCents, out decimal totalReais)
    {
        totalReais = default;
        if (totalCents < 0 || totalCents > MaximumSafeInteger)
        {
            return false;
        }

        var jsonNumber = totalCents / 100d;
        if (Math.Round(jsonNumber * 100d, MidpointRounding.ToEven) != totalCents)
        {
            return false;
        }

        totalReais = totalCents / 100m;
        return true;
    }
}
