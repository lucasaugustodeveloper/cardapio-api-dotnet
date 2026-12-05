using System.Reflection;
using Cardapio.Application.Menu;
using Cardapio.Application.Identity;
using Cardapio.Application.Orders;
using Cardapio.Application.Persistence;
using Cardapio.Application.Tables;
using Cardapio.Domain;
using Xunit;

namespace Cardapio.UnitTests;

public sealed class PersistenceRepositoryContractTests
{
    [Fact]
    public void Identity_store_keeps_refresh_rotation_and_revocation_as_atomic_store_operations()
    {
        AssertMethod(typeof(IIdentityStore), nameof(IIdentityStore.RotateRefreshTokenAsync),
            typeof(string), typeof(string), typeof(DateTimeOffset), typeof(CancellationToken));
        AssertMethod(typeof(IIdentityStore), nameof(IIdentityStore.RevokeRefreshFamilyAsync),
            typeof(string), typeof(DateTimeOffset), typeof(CancellationToken));
        Assert.Contains(nameof(RefreshRotationResult.ReuseDetected),
            typeof(RefreshRotationResult).GetProperties().Select(property => property.Name));
    }

    [Theory]
    [InlineData(typeof(IMenuRepository))]
    [InlineData(typeof(IOrderRepository))]
    [InlineData(typeof(ITableRepository))]
    public void Repository_contracts_do_not_expose_provider_or_query_types(Type repositoryType)
    {
        Assert.True(repositoryType.IsInterface);

        var exposedTypes = repositoryType.GetMethods()
            .SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType)
                .Append(method.ReturnType))
            .Select(UnwrapAsyncType)
            .ToArray();

        Assert.DoesNotContain(exposedTypes, IsProviderOrQueryType);
    }

    [Fact]
    public void Menu_repository_expresses_typed_search_and_category_delete_outcomes()
    {
        AssertMethod(typeof(IMenuRepository), nameof(IMenuRepository.SearchProductsAsync), typeof(ProductSearch), typeof(CancellationToken));
        AssertMethod(typeof(IMenuRepository), nameof(IMenuRepository.DeleteCategoryAsync), typeof(Guid), typeof(CancellationToken));
        Assert.Equal(new[] { "Deleted", "NotFound", "HasProducts" },
            Enum.GetNames<MenuCategoryDeleteResult>());
    }

    [Fact]
    public void Order_repository_expresses_atomic_snapshot_creation_and_conditional_status_changes()
    {
        AssertMethod(typeof(IOrderRepository), nameof(IOrderRepository.CreateOrderWithSnapshotsAsync), typeof(Order), typeof(CancellationToken));
        AssertMethod(typeof(IOrderRepository), nameof(IOrderRepository.ChangeStatusIfCurrentAsync), typeof(Guid), typeof(OrderStatus), typeof(OrderStatus), typeof(Guid), typeof(UserRole), typeof(DateTimeOffset), typeof(CancellationToken));
        AssertMethod(typeof(IOrderRepository), nameof(IOrderRepository.CancelParticipantOrderIfCurrentAsync), typeof(Guid), typeof(Guid), typeof(OrderStatus), typeof(DateTimeOffset), typeof(CancellationToken));
        Assert.Equal(new[] { "Applied", "NotFound", "Conflict" },
            Enum.GetNames<PersistenceWriteResult>());
    }

    [Fact]
    public void Table_repository_names_atomic_multi_entity_operations()
    {
        var names = typeof(ITableRepository).GetMethods().Select(method => method.Name).ToHashSet();

        Assert.Contains(nameof(ITableRepository.JoinParticipantAndOpenSessionAsync), names);
        Assert.Contains(nameof(ITableRepository.MutateBasketWithRevisionAsync), names);
        Assert.Contains(nameof(ITableRepository.SubmitBasketAsOrderAsync), names);
        Assert.Contains(nameof(ITableRepository.ExecuteTableOrderBatchAsync), names);
        Assert.Contains(nameof(ITableRepository.RequestAccountCloseAsync), names);
        Assert.Contains(nameof(ITableRepository.CloseAccountAsync), names);
    }

    private static void AssertMethod(Type contract, string name, params Type[] parameterTypes) =>
        Assert.NotNull(contract.GetMethod(name, parameterTypes));

    private static Type UnwrapAsyncType(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
            ? type.GetGenericArguments()[0]
            : type;

    private static bool IsProviderOrQueryType(Type type)
    {
        if (type.IsGenericType)
        {
            if (type.GetGenericTypeDefinition() == typeof(IQueryable<>)) return true;
            return type.GetGenericArguments().Any(IsProviderOrQueryType);
        }

        var ns = type.Namespace ?? string.Empty;
        return ns.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || ns.StartsWith("Microsoft.Data.SqlClient", StringComparison.Ordinal)
            || typeof(IQueryable).IsAssignableFrom(type);
    }
}
