using Microsoft.EntityFrameworkCore;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

/// <summary>
/// Configuração única do provedor, compartilhada pela API, pelas migrations e pelos testes.
/// Se cada um configurasse por conta própria, o snake_case de um lado e não do outro
/// geraria tabelas que "não existem".
/// </summary>
public static class SubscriptionsDbContextOptions
{
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return builder
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history", SubscriptionsDbContext.Schema))
            .UseSnakeCaseNamingConvention();
    }
}