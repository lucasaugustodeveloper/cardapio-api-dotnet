namespace Cardapio.Domain;

/// <summary>
/// A positive product or order price, represented as whole cents.
/// </summary>
public readonly record struct PriceCents
{
    public const int MaximumValue = int.MaxValue;

    private PriceCents(int value) => Value = value;

    public int Value { get; }

    public static bool TryCreate(int cents, out PriceCents price)
    {
        if (cents <= 0)
        {
            price = default;
            return false;
        }

        price = new PriceCents(cents);
        return true;
    }

    public static bool TryFromReais(decimal reais, out PriceCents price)
    {
        if (reais <= 0 || decimal.Round(reais, 2, MidpointRounding.ToZero) != reais)
        {
            price = default;
            return false;
        }

        if (reais > MaximumValue / 100m)
        {
            price = default;
            return false;
        }

        var cents = reais * 100m;
        price = new PriceCents(decimal.ToInt32(cents));
        return true;
    }

    public decimal ToReais() => Value / 100m;
}
