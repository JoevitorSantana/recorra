using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

/// <summary>Usada apenas pelo 'dotnet ef' (migrations), nunca em tempo de execução.</summary>
public sealed class SubscriptionsDbContextFactory : IDesignTimeDbContextFactory<SubscriptionsDbContext>
{
    private const string EnvironmentVariable = "RECORRA_SUBSCRIPTIONS_DB";

    // Apenas para desenvolvimento local (docker-compose da Parte 0).
    private const string LocalDevelopmentConnection =
        "Host=localhost;Port=5432;Database=recorra_subscriptions;Username=recorra;Password=recorra";

    public SubscriptionsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(EnvironmentVariable)
            ?? LocalDevelopmentConnection;

        var builder = new DbContextOptionsBuilder<SubscriptionsDbContext>();
        SubscriptionsDbContextOptions.Configure(builder, connectionString);

        return new SubscriptionsDbContext(builder.Options);
    }
}