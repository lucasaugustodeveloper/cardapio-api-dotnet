using Cardapio.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PersistenceRegistrationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void AddCardapioPersistence_rejects_missing_connection_string(string? connectionString)
    {
        var services = new ServiceCollection();

        Assert.ThrowsAny<ArgumentException>(() => services.AddCardapioPersistence(connectionString!));
    }

    [Fact]
    public void AddCardapioPersistence_registers_a_scoped_context()
    {
        var services = new ServiceCollection();
        services.AddCardapioPersistence("Server=localhost;Database=ModelOnly;User ID=unused;Password=unused;TrustServerCertificate=True");
        using var provider = services.BuildServiceProvider();

        using var firstScope = provider.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<CardapioDbContext>();
        var sameScope = firstScope.ServiceProvider.GetRequiredService<CardapioDbContext>();

        using var secondScope = provider.CreateScope();
        var second = secondScope.ServiceProvider.GetRequiredService<CardapioDbContext>();

        Assert.Same(first, sameScope);
        Assert.NotSame(first, second);
    }
}
