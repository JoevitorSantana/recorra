using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Infra.Data.Persistence;
using Recorra.Billing.IntegrationTests.Infrastructure;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.Contracts.Billing;

namespace Recorra.Billing.IntegrationTests.Jobs;

public sealed class InvoiceIssuingTests(BillingFixture fixture) : BillingTestBase(fixture)
{
    private const int Schedules = 300;

    [Fact(DisplayName = nameof(ThreeReplicasAtOnce_ShouldIssueEachPeriodExactlyOnce))]
    [Trait("Integration", "Concurrency")]
    public async Task ThreeReplicasAtOnce_ShouldIssueEachPeriodExactlyOnce()
    {
        await SeedSchedulesAsync(Schedules);

        // Três "pods", cada um com 4 lotes em paralelo: 12 transações disputando 300 agendas.
        var results = await Task.WhenAll(
            Fixture.IssuingJob.RunOnceAsync(CancellationToken.None),
            Fixture.IssuingJob.RunOnceAsync(CancellationToken.None),
            Fixture.IssuingJob.RunOnceAsync(CancellationToken.None));

        results.Sum().ShouldBe(Schedules);   // cada agenda processada por exatamente um lote

        await using var dbContext = Fixture.CreateDbContext();
        (await dbContext.Invoices.CountAsync()).ShouldBe(Schedules);
        (await dbContext.Invoices.Select(invoice => invoice.SubscriptionId).Distinct().CountAsync()).ShouldBe(Schedules);
        (await dbContext.Schedules.AllAsync(schedule => schedule.NextPeriodIndex == 1)).ShouldBeTrue();
        (await dbContext.Set<OutboxMessage>().CountAsync(message => message.EventType == nameof(InvoiceIssuedV1)))
            .ShouldBe(Schedules);
    }

    [Fact(DisplayName = nameof(RunningAgainTheSameDay_ShouldIssueNothing))]
    [Trait("Integration", "Concurrency")]
    public async Task RunningAgainTheSameDay_ShouldIssueNothing()
    {
        await SeedSchedulesAsync(10);
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        var secondRun = await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        secondRun.ShouldBe(0);
        await using var dbContext = Fixture.CreateDbContext();
        (await dbContext.Invoices.CountAsync()).ShouldBe(10);
    }

    [Fact(DisplayName = nameof(UniqueConstraint_ShouldRejectASecondInvoiceForTheSamePeriod))]
    [Trait("Integration", "Concurrency")]
    public async Task UniqueConstraint_ShouldRejectASecondInvoiceForTheSamePeriod()
    {
        // A última linha de defesa: mesmo que o código erre, o banco recusa.
        var schedule = (await SeedSchedulesAsync(1)).Single();
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        await using var scope = Fixture.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<BillingDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        dbContext.Invoices.Add(Invoice.Issue(
            schedule.TenantId, schedule.Id, schedule.CustomerId,
            BillingPeriod.For(schedule.BillingAnchor, schedule.Cycle, 0),
            Money.Of(149.90m), BillingFixture.Start));

        var exception = await Should.ThrowAsync<UniqueConstraintViolationException>(
            () => unitOfWork.CommitAsync(CancellationToken.None));
        exception.ConstraintName.ShouldBe("ux_invoices_subscription_period");
    }
}