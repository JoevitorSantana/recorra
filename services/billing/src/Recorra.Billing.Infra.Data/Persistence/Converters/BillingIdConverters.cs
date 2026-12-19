using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;

namespace Recorra.Billing.Infra.Data.Persistence.Converters;

internal sealed class SubscriptionIdConverter()
    : ValueConverter<SubscriptionId, Guid>(id => id.Value, value => new SubscriptionId(value))
{
}

internal sealed class CustomerIdConverter()
    : ValueConverter<CustomerId, Guid>(id => id.Value, value => new CustomerId(value))
{
}

internal sealed class InvoiceIdConverter()
    : ValueConverter<InvoiceId, Guid>(id => id.Value, value => new InvoiceId(value))
{
}

internal sealed class DunningProcessIdConverter()
    : ValueConverter<DunningProcessId, Guid>(id => id.Value, value => new DunningProcessId(value))
{
}