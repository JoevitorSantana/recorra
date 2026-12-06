using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.BuildingBlocks.Infrastructure.Persistence;

public sealed class TenantIdConverter()
    : ValueConverter<TenantId, Guid>(id => id.Value, value => new TenantId(value))
{
}

/// <summary>O Npgsql só grava DateTimeOffset em 'timestamptz' com offset zero: normaliza para UTC.</summary>
public sealed class UtcDateTimeOffsetConverter()
    : ValueConverter<DateTimeOffset, DateTimeOffset>(value => value.ToUniversalTime(), value => value)
{
}