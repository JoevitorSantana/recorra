using Microsoft.EntityFrameworkCore;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Testcontainers.PostgreSql;

namespace Recorra.Subscriptions.IntegrationTests.Infrastructure;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("recorra_subscriptions_tests")
        .WithUsername("recorra")
        .WithPassword("recorra")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        // Aplica as MESMAS migrations que vão para produção: testa também as migrations.
        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public SubscriptionsDbContext CreateDbContext()
    {
        var builder = new DbContextOptionsBuilder<SubscriptionsDbContext>();
        SubscriptionsDbContextOptions.Configure(builder, ConnectionString);
        return new SubscriptionsDbContext(builder.Options);
    }
}

[CollectionDefinition(nameof(PostgresCollection))]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
}