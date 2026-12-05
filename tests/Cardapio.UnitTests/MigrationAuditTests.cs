using Cardapio.Infrastructure.Persistence;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class MigrationAuditTests
{
    [Fact]
    public void Compare_accepts_identical_inventories()
    {
        var source = Inventory();

        var differences = MigrationAudit.Compare(source, Inventory());

        Assert.Empty(differences);
    }

    [Fact]
    public void Compare_reports_missing_rows_without_exposing_their_content()
    {
        var source = Inventory();
        var target = Inventory() with
        {
            Tables = [new MigrationTableFingerprint("Order", 1, new string('b', 64))]
        };

        var differences = MigrationAudit.Compare(source, target);

        Assert.Contains(differences, difference => difference.Table == "Order" && difference.Field == "Count");
        Assert.DoesNotContain("secret-hash", string.Join(' ', differences.Select(value => value.ToString())));
    }

    [Fact]
    public void Compare_detects_changed_snapshots_or_hashes_with_equal_counts()
    {
        var source = Inventory();
        var target = Inventory() with
        {
            Tables = [new MigrationTableFingerprint("Order", 2, new string('b', 64))]
        };

        var differences = MigrationAudit.Compare(source, target);

        Assert.Contains(differences, difference => difference.Table == "Order" && difference.Field == "Sha256");
    }

    [Fact]
    public void Compare_detects_changed_financial_totals_even_when_table_fingerprints_match()
    {
        var source = Inventory();
        var target = Inventory() with { OrderTotalCents = 1001 };

        var differences = MigrationAudit.Compare(source, target);

        Assert.Contains(differences, difference => difference.Table == "Totals" && difference.Field == "OrderTotalCents");
    }

    [Fact]
    public void Compare_detects_missing_entity_types()
    {
        var source = Inventory();
        var target = Inventory() with { Tables = [] };

        var differences = MigrationAudit.Compare(source, target);

        Assert.Contains(differences, difference => difference.Table == "Order" && difference.Field == "MissingTable");
    }

    private static MigrationInventory Inventory() => new(
        [new MigrationTableFingerprint("Order", 2, new string('a', 64))],
        OrderTotalCents: 1000,
        OrderItemLineTotalCents: 1000,
        ClosedAccountTotalCents: 1000);
}
