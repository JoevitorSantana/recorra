using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Converters;

// Cada Id fortemente tipado vira um uuid no banco, e volta a ser o tipo do domínio na leitura.

internal sealed class TenantIdConverter()
    : ValueConverter<TenantId, Guid>(id => id.Value, value => new TenantId(value))
{
}

internal sealed class PlanIdConverter()
    : ValueConverter<PlanId, Guid>(id => id.Value, value => new PlanId(value))
{
}

internal sealed class CustomerIdConverter()
    : ValueConverter<CustomerId, Guid>(id => id.Value, value => new CustomerId(value))
{
}

internal sealed class SubscriptionIdConverter()
    : ValueConverter<SubscriptionId, Guid>(id => id.Value, value => new SubscriptionId(value))
{
}