using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.Subscriptions.Infra.Data.Persistence;
using Testcontainers.PostgreSql;

namespace Recorra.Subscriptions.EndToEndTests.Infrastructure;

/// <summary>Sobe a API em memória, apontando para um Postgres descartável.</summary>
public sealed class RecorraApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("recorra_subscriptions_e2e")
        .WithUsername("recorra")
        .WithPassword("recorra")
        .Build();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        var options = new DbContextOptionsBuilder<SubscriptionsDbContext>();
        SubscriptionsDbContextOptions.Configure(options, _postgres.GetConnectionString());

        await using var dbContext = new SubscriptionsDbContext(options.Options);
        await dbContext.Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SubscriptionsDb", _postgres.GetConnectionString());
        builder.UseSetting("Messaging:Enabled", "false");
    }

    /// <summary>Um HttpClient já identificado como um tenant novo (isolamento por teste).</summary>
    public HttpClient CreateTenantClient(Guid? tenantId = null)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(
            TenantResolutionMiddleware.HeaderName, (tenantId ?? Guid.CreateVersion7()).ToString());
        return client;
    }
}

[CollectionDefinition(nameof(ApiCollection))]
public sealed class ApiCollection : ICollectionFixture<RecorraApiFactory>
{
}