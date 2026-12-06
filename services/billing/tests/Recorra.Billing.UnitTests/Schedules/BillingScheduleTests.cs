using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Schedules;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Schedules;

public class BillingScheduleTests
{
    [Fact(DisplayName = nameof(Create_ShouldStartAtFirstPeriod_InvoicingBeforeTheAnchor))]
    [Trait("Domain", "BillingSchedule")]
    public void Create_ShouldStartAtFirstPeriod_InvoicingBeforeTheAnchor()
    {
        var schedule = NewSchedule(anchor: "2026-12-01", leadDays: 5);

        schedule.Status.ShouldBe(BillingScheduleStatus.Active);
        schedule.NextPeriodIndex.ShouldBe(0);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-11-26"));
        schedule.NextPeriod().Start.ShouldBe(Date("2026-12-01"));
    }

    [Theory(DisplayName = nameof(Create_WithLeadDaysOutsidePixWindow_ShouldThrow))]
    [Trait("Domain", "BillingSchedule")]
    [InlineData(1)]
    [InlineData(11)]
    public void Create_WithLeadDaysOutsidePixWindow_ShouldThrow(int leadDays)
    {
        Should.Throw<DomainException>(() => NewSchedule(leadDays: leadDays));
    }

    [Theory(DisplayName = nameof(IsDue_ShouldCompareWithTheInvoiceDate))]
    [Trait("Domain", "BillingSchedule")]
    [InlineData("2026-11-25", false)]
    [InlineData("2026-11-26", true)]
    [InlineData("2026-12-15", true)]
    public void IsDue_ShouldCompareWithTheInvoiceDate(string today, bool expected)
    {
        var schedule = NewSchedule(anchor: "2026-12-01", leadDays: 5);

        schedule.IsDue(Date(today)).ShouldBe(expected);
    }

    [Fact(DisplayName = nameof(IsDue_WhenPaused_ShouldBeFalse))]
    [Trait("Domain", "BillingSchedule")]
    public void IsDue_WhenPaused_ShouldBeFalse()
    {
        var schedule = NewSchedule(anchor: "2026-12-01");
        schedule.Pause();

        schedule.IsDue(Date("2026-12-15")).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Advance_ShouldMoveToNextPeriod_WithoutDrift))]
    [Trait("Domain", "BillingSchedule")]
    public void Advance_ShouldMoveToNextPeriod_WithoutDrift()
    {
        // O problema do dia 31 (Parte 1), agora do lado do Billing.
        var schedule = NewSchedule(anchor: "2026-01-31", leadDays: 5);

        schedule.Advance();
        schedule.NextPeriodIndex.ShouldBe(1);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-02-23"));   // 28/02 - 5

        schedule.Advance();
        schedule.NextPeriodIndex.ShouldBe(2);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-03-26"));   // 31/03 - 5: voltou ao dia 31
    }

    [Fact(DisplayName = nameof(Advance_WhenNotActive_ShouldThrow))]
    [Trait("Domain", "BillingSchedule")]
    public void Advance_WhenNotActive_ShouldThrow()
    {
        var schedule = NewSchedule();
        schedule.Pause();

        Should.Throw<DomainException>(schedule.Advance);
    }

    [Fact(DisplayName = nameof(Resume_ShouldSkipPeriodsThatEndedWhilePaused))]
    [Trait("Domain", "BillingSchedule")]
    public void Resume_ShouldSkipPeriodsThatEndedWhilePaused()
    {
        var schedule = NewSchedule(anchor: "2026-01-01", leadDays: 5);
        schedule.Pause();

        // Retoma em 15/04: janeiro, fevereiro e março terminaram; abril está em curso.
        schedule.Resume(Date("2026-04-15"));

        schedule.Status.ShouldBe(BillingScheduleStatus.Active);
        schedule.NextPeriodIndex.ShouldBe(3);
        schedule.NextInvoiceOn.ShouldBe(Date("2026-03-27"));   // 01/04 - 5: já vencida, sai no próximo ciclo do job
    }

    [Fact(DisplayName = nameof(PauseOrResume_WhenEnded_ShouldStayEnded))]
    [Trait("Domain", "BillingSchedule")]
    public void PauseOrResume_WhenEnded_ShouldStayEnded()
    {
        var schedule = NewSchedule();
        schedule.End();

        schedule.Pause();
        schedule.Resume(Date("2026-12-15"));
        schedule.End();

        schedule.Status.ShouldBe(BillingScheduleStatus.Ended);
    }

    private static BillingSchedule NewSchedule(
        string anchor = "2026-12-01", BillingCycle cycle = BillingCycle.Monthly, int leadDays = 5) =>
        BillingSchedule.Create(
            new SubscriptionId(Guid.CreateVersion7()),
            TenantId.New(),
            new CustomerId(Guid.CreateVersion7()),
            Money.Of(149.90m),
            cycle,
            Date(anchor),
            leadDays,
            Now);
}