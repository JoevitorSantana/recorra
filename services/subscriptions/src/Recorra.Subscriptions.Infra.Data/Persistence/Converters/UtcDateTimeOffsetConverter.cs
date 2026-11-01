using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Recorra.Subscriptions.Infra.Data.Persistence.Converters;

/// <summary>
/// O Npgsql só aceita gravar DateTimeOffset em 'timestamptz' com offset zero (UTC).
/// Este conversor normaliza qualquer offset antes de gravar.
/// </summary>
internal sealed class UtcDateTimeOffsetConverter()
    : ValueConverter<DateTimeOffset, DateTimeOffset>(value => value.ToUniversalTime(), value => value)
{
}