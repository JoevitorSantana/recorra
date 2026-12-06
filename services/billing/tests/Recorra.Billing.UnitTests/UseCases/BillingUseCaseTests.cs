using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Recorra.Billing.Application;
using Recorra.Billing.Application.Dunning.AdvanceDunning;
using Recorra.Billing.Application.IntegrationEvents;
using Recorra.Billing.Application.Invoices.IssueDueInvoices;
using Recorra.Billing.Application.Invoices.PayInvoice;
using Recorra.Billing.Application.Schedules.CreateBillingSchedule;
using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Schedules;
using Recorra.Billing.UnitTests.Invoices;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Contracts.Billing;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.UseCases;

public class BillingUseCaseTests
{
    private static readonly DateOnly Today = Date("2026-11-26");

    private readonly IBillingScheduleRepository _schedules = Substitute.For<IBillingScheduleRepository>();
    private readonly IInvoiceRepository _invoices = Substitute.For<IInvoiceRepository>();
    private readonly IDunningProcessRepository _dunning = Substitute.For<IDunningProcessRepository>();
    private readonly FakeTimeProvider _time = new(Now);

    // ---------- IssueDueInvoices ----------

    [Fact(DisplayName = nameof(IssueDueInvoices_ShouldIssueAndAdvanceEachClaimedSchedule))]
    [Trait("Application", "Billing")]
    public async Task IssueDueInvoices_ShouldIssueAndAdvanceEachClaimedSchedule()
    {
        var first = NewSchedule();
        var second = NewSchedule();
        _schedules.ClaimDueAsync(Today, 100, Arg.Any<CancellationToken>()).Returns(new[] { first, second });
        _invoices.GetIssuedPeriodsAsync(Arg.Any<IReadOnlyCollection<SubscriptionId>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<IssuedPeriod>());

        var result = await NewIssueHandler().Handle(new IssueDueInvoicesCommand(Today, 100), CancellationToken.None);

        result.Value.ShouldBe(2);
        await _invoices.Received(2).AddAsync(Arg.Is<Invoice>(i => i.PeriodIndex == 0), Arg.Any<CancellationToken>());
        first.NextPeriodIndex.ShouldBe(1);
        second.NextPeriodIndex.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(IssueDueInvoices_WhenPeriodAlreadyIssued_ShouldOnlyAdvance))]
    [Trait("Application", "Billing")]
    public async Task IssueDueInvoices_WhenPeriodAlreadyIssued_ShouldOnlyAdvance()
    {
        var schedule = NewSchedule();
        _schedules.ClaimDueAsync(Today, 100, Arg.Any<CancellationToken>()).Returns(new[] { schedule });
        _invoices.GetIssuedPeriodsAsync(Arg.Any<IReadOnlyCollection<SubscriptionId>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<IssuedPeriod> { new(schedule.Id, 0) });

        var result = await NewIssueHandler().Handle(new IssueDueInvoicesCommand(Today, 100), CancellationToken.None);

        result.Value.ShouldBe(1);   // processou a agenda...
        await _invoices.DidNotReceive().AddAsync(Arg.Any<Invoice>(), Arg.Any<CancellationToken>());   // ...sem duplicar
        schedule.NextPeriodIndex.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(IssueDueInvoices_WhenNothingIsDue_ShouldReturnZero))]
    [Trait("Application", "Billing")]
    public async Task IssueDueInvoices_WhenNothingIsDue_ShouldReturnZero()
    {
        _schedules.ClaimDueAsync(Today, 100, Arg.Any<CancellationToken>()).Returns(Array.Empty<BillingSchedule>());

        var result = await NewIssueHandler().Handle(new IssueDueInvoicesCommand(Today, 100), CancellationToken.None);

        result.Value.ShouldBe(0);
    }

    // ---------- CreateBillingSchedule ----------

    [Fact(DisplayName = nameof(CreateBillingSchedule_WhenAlreadyExists_ShouldDoNothing))]
    [Trait("Application", "Billing")]
    public async Task CreateBillingSchedule_WhenAlreadyExists_ShouldDoNothing()
    {
        var command = new CreateBillingScheduleCommand(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            149.90m, "BRL", "Monthly", Date("2026-12-01"));
        _schedules.ExistsAsync(command.SubscriptionId, Arg.Any<CancellationToken>()).Returns(true);

        var handler = new CreateBillingScheduleCommandHandler(_schedules, BillingPolicies.Default, _time);
        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _schedules.DidNotReceive().AddAsync(Arg.Any<BillingSchedule>(), Arg.Any<CancellationToken>());
    }

    [Theory(DisplayName = nameof(CreateBillingScheduleValidator_UnknownCycle_ShouldFail))]
    [Trait("Application", "Billing")]
    [InlineData("Weekly")]
    [InlineData("2")]
    [InlineData("monthly")]
    public void CreateBillingScheduleValidator_UnknownCycle_ShouldFail(string cycle)
    {
        var command = new CreateBillingScheduleCommand(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            149.90m, "BRL", cycle, Date("2026-12-01"));

        var result = new CreateBillingScheduleCommandValidator().Validate(command);

        result.IsValid.ShouldBeFalse();
    }

    // ---------- PayInvoice ----------

    [Fact(DisplayName = nameof(PayInvoice_DuringDunning_ShouldPayAndStopTheProcess))]
    [Trait("Application", "Billing")]
    public async Task PayInvoice_DuringDunning_ShouldPayAndStopTheProcess()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Overdue).Build();
        var process = DunningProcess.Start(
            invoice.TenantId, invoice.Id, invoice.SubscriptionId, invoice.DueDate, DunningPolicy.Default, Now);
        _invoices.GetByIdAsync(invoice.TenantId, invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);
        _dunning.GetByInvoiceAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(process);

        var handler = new PayInvoiceCommandHandler(_invoices, _dunning, _time);
        var result = await handler.Handle(new PayInvoiceCommand(invoice.TenantId, invoice.Id, "E2E-9"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        process.Status.ShouldBe(DunningStatus.Recovered);
    }

    // ---------- AdvanceDunning ----------

    [Fact(DisplayName = nameof(AdvanceDunning_OnLastStep_ShouldMarkInvoiceUncollectible))]
    [Trait("Application", "Billing")]
    public async Task AdvanceDunning_OnLastStep_ShouldMarkInvoiceUncollectible()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Overdue).Build();
        var process = DunningProcess.Start(
            invoice.TenantId, invoice.Id, invoice.SubscriptionId, invoice.DueDate, DunningPolicy.Default, Now);
        foreach (var day in new[] { "2026-12-02", "2026-12-04", "2026-12-06" })
            process.ExecuteNextStep(DunningPolicy.Default, Date(day), Now);

        var giveUpDay = Date("2026-12-08");
        _dunning.ClaimDueAsync(giveUpDay, 50, Arg.Any<CancellationToken>()).Returns(new[] { process });
        _invoices.GetByIdAsync(invoice.TenantId, invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);

        var handler = new AdvanceDunningCommandHandler(_dunning, _invoices, BillingPolicies.Default, _time);
        var result = await handler.Handle(new AdvanceDunningCommand(giveUpDay, 50), CancellationToken.None);

        result.Value.ShouldBe(1);
        process.Status.ShouldBe(DunningStatus.Exhausted);
        invoice.Status.ShouldBe(InvoiceStatus.Uncollectible);
    }

    // ---------- Mapeador ----------

    [Fact(DisplayName = nameof(Mapper_InvoicePaid_ShouldPublishOnInvoiceTopicKeyedBySubscription))]
    [Trait("Application", "Billing")]
    public void Mapper_InvoicePaid_ShouldPublishOnInvoiceTopicKeyedBySubscription()
    {
        var invoice = new InvoiceBuilder().Build();
        invoice.MarkPaid("E2E-1", Now);
        var domainEvent = invoice.DomainEvents.Single();

        var outgoing = new BillingIntegrationEventMapper().Map(invoice, domainEvent).Single();

        outgoing.Topic.ShouldBe(BillingTopics.Invoice);
        outgoing.Key.ShouldBe(invoice.SubscriptionId.ToString());
        var contract = outgoing.Event.ShouldBeOfType<InvoicePaidV1>();
        contract.EventId.ShouldBe(domainEvent.EventId);
        contract.PeriodIndex.ShouldBe(0);
        contract.Amount.ShouldBe(149.90m);
    }

    private IssueDueInvoicesCommandHandler NewIssueHandler() => new(_schedules, _invoices, _time);

    private static BillingSchedule NewSchedule() =>
        BillingSchedule.Create(
            new SubscriptionId(Guid.CreateVersion7()),
            TenantId.New(),
            new CustomerId(Guid.CreateVersion7()),
            Money.Of(149.90m),
            BillingCycle.Monthly,
            Date("2026-12-01"),
            leadDays: 5,
            Now);
}