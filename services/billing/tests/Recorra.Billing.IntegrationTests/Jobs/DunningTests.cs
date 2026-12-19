using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Recorra.Billing.Application.Invoices.PayInvoice;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.IntegrationTests.Infrastructure;
using Recorra.BuildingBlocks.Application.Abstractions;
using Recorra.BuildingBlocks.Infrastructure.Outbox;
using Recorra.Contracts.Billing;

namespace Recorra.Billing.IntegrationTests.Jobs;

public sealed class DunningTests(BillingFixture fixture) : BillingTestBase(fixture)
{
    // Âncora 01/12 → vence 01/12. Datas em UTC ao meio-dia (09:00 em São Paulo).
    private static readonly DateTimeOffset DayAfterDue = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GiveUpDay = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact(DisplayName = nameof(UnpaidInvoice_ShouldBecomeOverdueAndRequestARetry))]
    [Trait("Integration", "Dunning")]
    public async Task UnpaidInvoice_ShouldBecomeOverdueAndRequestARetry()
    {
        await SeedSchedulesAsync(1);
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);

        Fixture.Clock.SetUtcNow(DayAfterDue);
        await Fixture.DunningJob.RunOnceAsync(CancellationToken.None);

        await using var dbContext = Fixture.CreateDbContext();
        var invoice = await dbContext.Invoices.SingleAsync();
        invoice.Status.ShouldBe(InvoiceStatus.Overdue);

        var process = await dbContext.DunningProcesses.SingleAsync();
        process.RetryAttempts.ShouldBe(1);
        process.NextActionOn.ShouldBe(new DateOnly(2026, 12, 4));

        var events = await dbContext.Set<OutboxMessage>().Select(message => message.EventType).ToListAsync();
        events.ShouldContain(nameof(InvoiceOverdueV1));
        events.ShouldContain(nameof(InvoiceChargeRetryRequestedV1));
    }

    [Fact(DisplayName = nameof(PaymentLosingTheRaceToTheGiveUp_ShouldStillEndPaid))]
    [Trait("Integration", "Dunning")]
    public async Task PaymentLosingTheRaceToTheGiveUp_ShouldStillEndPaid()
    {
        // Prepara: fatura vencida, régua no último passo (as 3 retentativas já foram feitas).
        await SeedSchedulesAsync(1);
        await Fixture.IssuingJob.RunOnceAsync(CancellationToken.None);
        Fixture.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        await Fixture.DunningJob.RunOnceAsync(CancellationToken.None);   // vence + D+1, D+3, D+5 de uma vez

        Fixture.Clock.SetUtcNow(GiveUpDay);
        Invoice invoice;
        await using (var dbContext = Fixture.CreateDbContext())
            invoice = await dbContext.Invoices.AsNoTracking().SingleAsync();

        // A: o pagamento lê e altera, mas ainda não gravou.
        await using var paymentScope = Fixture.Services.CreateAsyncScope();
        var invoices = paymentScope.ServiceProvider.GetRequiredService<IInvoiceRepository>();
        var dunning = paymentScope.ServiceProvider.GetRequiredService<IDunningProcessRepository>();
        var unitOfWork = paymentScope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var loaded = await invoices.GetByIdAsync(invoice.TenantId, invoice.Id, CancellationToken.None);
        loaded!.MarkPaid("E2E-RACE", GiveUpDay);
        (await dunning.GetByInvoiceAsync(invoice.Id, CancellationToken.None))!.Resolve(GiveUpDay);

        // B: a régua desiste e grava primeiro.
        await Fixture.DunningJob.RunOnceAsync(CancellationToken.None);

        // A grava: o xmin mudou.
        await Should.ThrowAsync<ConcurrencyConflictException>(() => unitOfWork.CommitAsync(CancellationToken.None));

        // A repete o comando inteiro, do zero (um minuto depois, como faria o retry do consumidor).
        Fixture.Clock.SetUtcNow(GiveUpDay.AddMinutes(1));
        var retry = await Fixture.Runner.SendAsync(
            new PayInvoiceCommand(invoice.TenantId, invoice.Id, "E2E-RACE"), CancellationToken.None);
        retry.IsSuccess.ShouldBeTrue();

        await using var verify = Fixture.CreateDbContext();
        (await verify.Invoices.SingleAsync()).Status.ShouldBe(InvoiceStatus.Paid);
        (await verify.DunningProcesses.SingleAsync()).Status.ShouldBe(DunningStatus.Exhausted);

        var events = await verify.Set<OutboxMessage>()
            .OrderBy(message => message.OccurredAt)
            .Select(message => message.EventType)
            .ToListAsync();
        events.ShouldContain(nameof(InvoiceUncollectibleV1));
        events.Last().ShouldBe(nameof(InvoicePaidV1));   // o Subscriptions suspende e, em seguida, reativa
    }
}