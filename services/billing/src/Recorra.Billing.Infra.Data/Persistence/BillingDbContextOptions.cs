using Microsoft.EntityFrameworkCore;

namespace Recorra.Billing.Infra.Data.Persistence;

public static class BillingDbContextOptions
{
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return builder
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history", BillingDbContext.Schema))
            .UseSnakeCaseNamingConvention();
    }
}