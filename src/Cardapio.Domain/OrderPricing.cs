namespace Cardapio.Domain;

public readonly record struct OrderLinePriceInput(PriceCents UnitPrice, int Quantity);

public readonly record struct OrderLinePriceTotal(int UnitPriceCents, int Quantity, int LineTotalCents);

public sealed record OrderPriceTotals(int SubtotalCents, int TotalCents, IReadOnlyList<OrderLinePriceTotal> Items);

public static class OrderPricing
{
    public const int MaximumItemCount = 50;
    public const int MinimumQuantity = 1;
    public const int MaximumQuantity = 99;

    public static bool TryCalculate(IReadOnlyList<OrderLinePriceInput>? items, out OrderPriceTotals totals)
    {
        totals = default!;
        if (items is null || items.Count is < 1 or > MaximumItemCount)
        {
            return false;
        }

        var lineTotals = new List<OrderLinePriceTotal>(items.Count);
        long subtotalCents = 0;

        foreach (var item in items)
        {
            if (item.UnitPrice.Value <= 0 || item.Quantity is < MinimumQuantity or > MaximumQuantity)
            {
                return false;
            }

            var lineTotalCents = (long)item.UnitPrice.Value * item.Quantity;
            subtotalCents += lineTotalCents;
            if (subtotalCents > PriceCents.MaximumValue)
            {
                return false;
            }

            lineTotals.Add(new OrderLinePriceTotal(
                item.UnitPrice.Value,
                item.Quantity,
                (int)lineTotalCents));
        }

        var totalCents = (int)subtotalCents;
        totals = new OrderPriceTotals(totalCents, totalCents, lineTotals.AsReadOnly());
        return true;
    }
}
