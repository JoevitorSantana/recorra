using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Domain.SharedKernel;

namespace Recorra.Billing.IntegrationTests.Infrastructure;

[Collection(nameof(BillingCollection))]
public abstract class BillingTestBase(BillingFixture fixture) : IAsyncLifetime
{
    protected BillingFixture Fixture { get; } = fixture;

    public Task InitializeAsync() => Fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Agendas mensais com âncora em 01/12 e 5 dias de antecedência: vencem em 26/11.</summary>
    protected async Task<IReadOnlyList<BillingSchedule>> SeedSchedulesAsync(int count, TenantId? tenantId = null)
    {
        var tenant = tenantId ?? TenantId.New();
        var schedules = Enumerable.Range(0, count)
            .Select(_ => BillingSchedule.Create(
                new SubscriptionId(Guid.CreateVersion7()),
                tenant,
                new CustomerId(Guid.CreateVersion7()),
                Money.Of(149.90m),
                BillingCycle.Monthly,
                new DateOnly(2026, 12, 1),
                leadDays: 5,
                BillingFixture.Start))
            .ToList();

        await using var dbContext = Fixture.CreateDbContext();
        dbContext.Schedules.AddRange(schedules);
        await dbContext.SaveChangesAsync();
        return schedules;
    }
}