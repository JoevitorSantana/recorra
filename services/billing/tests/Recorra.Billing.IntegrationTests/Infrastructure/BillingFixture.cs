using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Application;
using Recorra.Billing.Infra.Data;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.Billing.Worker.Jobs;
using Recorra.BuildingBlocks.Infrastructure.Locking;
using Recorra.BuildingBlocks.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Recorra.Billing.IntegrationTests.Infrastructure;

/// <summary>Postgres + Redis reais e a mesma composição do Worker (sem Kafka).</summary>
public sealed class BillingFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17")
        .WithDatabase("recorra_billing_tests")
        .WithUsername("recorra")
        .WithPassword("recorra")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7.4").Build();

    private ServiceProvider? _services;

    /// <summary>26/11/2026 12:00 UTC = 09:00 em São Paulo. Cada teste ajusta o que precisar.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    public ManualTimeProvider Clock { get; } = new(Start);

    public IServiceProvider Services => _services ?? throw new InvalidOperationException("Fixture não inicializada.");

    public TransactionalCommandRunner<BillingDbContext> Runner =>
        Services.GetRequiredService<TransactionalCommandRunner<BillingDbContext>>();

    internal InvoiceIssuingJob IssuingJob => Services.GetRequiredService<InvoiceIssuingJob>();

    internal DunningJob DunningJob => Services.GetRequiredService<DunningJob>();

    public IDistributedLock Lock => Services.GetRequiredService<IDistributedLock>();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);   // antes: os TryAdd das camadas o respeitam
        services.AddBillingApplication();
        services.AddBillingInfrastructure(_postgres.GetConnectionString());
        services.AddRedisDistributedLock(_redis.GetConnectionString());
        services.Configure<BillingJobsOptions>(options =>
        {
            options.BatchSize = 25;          // lotes pequenos: muitos lotes, mais chance de colisão
            options.IssuingParallelism = 4;
        });

        // Os jobs como objetos comuns: os testes chamam RunOnceAsync, sem o laço do BackgroundService.
        services.AddSingleton<InvoiceIssuingJob>();
        services.AddSingleton<DunningJob>();

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
            await _services.DisposeAsync();

        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask());
    }

    public BillingDbContext CreateDbContext()
    {
        var builder = new DbContextOptionsBuilder<BillingDbContext>();
        BillingDbContextOptions.Configure(builder, _postgres.GetConnectionString());
        return new BillingDbContext(builder.Options);
    }

    /// <summary>Jobs são cross-tenant: cada teste começa com as tabelas vazias.</summary>
    public async Task ResetAsync()
    {
        Clock.SetUtcNow(Start);

        await using var dbContext = CreateDbContext();
        await dbContext.Database.ExecuteSqlRawAsync("""
            TRUNCATE billing.dunning_processes, billing.invoices, billing.billing_schedules,
                     messaging.outbox_messages, messaging.inbox_messages
            """);
    }
}

[CollectionDefinition(nameof(BillingCollection))]
public sealed class BillingCollection : ICollectionFixture<BillingFixture>
{
}

/// <summary>
/// Relógio que o teste ajusta livremente, inclusive para trás (o FakeTimeProvider da Parte 2
/// só anda para frente, e aqui cada teste volta ao início).
/// </summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _utcNow = start;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void SetUtcNow(DateTimeOffset value) => _utcNow = value;
}