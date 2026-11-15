using Microsoft.EntityFrameworkCore;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure;
using Recorra.Subscriptions.Domain.Customers;
using Recorra.Subscriptions.Domain.Plans;
using Recorra.Subscriptions.Domain.Subscriptions;
using Recorra.Subscriptions.Infra.Data.Idempotency;
using Recorra.Subscriptions.Infra.Data.Persistence.Converters;

namespace Recorra.Subscriptions.Infra.Data.Persistence;

public sealed class SubscriptionsDbContext(DbContextOptions<SubscriptionsDbContext> options)
    : DbContext(options)
{
    public const string Schema = "subscriptions";

    public DbSet<Plan> Plans => Set<Plan>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SubscriptionsDbContext).Assembly);
        modelBuilder.ApplyMessagingTables();
    }

    /// <summary>
    /// Convenções globais: valem para TODA propriedade daquele tipo, em qualquer entidade.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<TenantId>().HaveConversion<TenantIdConverter>();
        configurationBuilder.Properties<PlanId>().HaveConversion<PlanIdConverter>();
        configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();
        configurationBuilder.Properties<SubscriptionId>().HaveConversion<SubscriptionIdConverter>();

        // Também se aplica a DateTimeOffset? (o EF trata o tipo anulável junto).
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }
}