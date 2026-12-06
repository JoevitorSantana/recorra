using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Dunning.Events;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Dunning;

public class DunningProcessTests
{
    private static readonly DateOnly DueDate = Date("2026-12-01");

    [Fact(DisplayName = nameof(Start_ShouldScheduleFirstStep))]
    [Trait("Domain", "Dunning")]
    public void Start_ShouldScheduleFirstStep()
    {
        var process = NewProcess();

        process.Status.ShouldBe(DunningStatus.Running);
        process.NextActionOn.ShouldBe(Date("2026-12-02"));
        process.IsDue(Date("2026-12-01")).ShouldBeFalse();
        process.IsDue(Date("2026-12-02")).ShouldBeTrue();
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_Retry_ShouldRequestRetryAndScheduleNext))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_Retry_ShouldRequestRetryAndScheduleNext()
    {
        var process = NewProcess();

        var action = process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-02"), Now);

        action.ShouldBe(DunningAction.RetryCharge);
        process.RetryAttempts.ShouldBe(1);
        process.NextActionOn.ShouldBe(Date("2026-12-04"));
        process.DomainEvents.Single().ShouldBeOfType<DunningRetryRequested>().Attempt.ShouldBe(1);
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_ThroughWholePolicy_ShouldExhaust))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_ThroughWholePolicy_ShouldExhaust()
    {
        var process = NewProcess();

        process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-02"), Now);
        process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-04"), Now);
        process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-06"), Now);
        var last = process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-08"), Now);

        last.ShouldBe(DunningAction.GiveUp);
        process.Status.ShouldBe(DunningStatus.Exhausted);
        process.RetryAttempts.ShouldBe(3);
        process.NextActionOn.ShouldBeNull();
        process.FinishedAt.ShouldBe(Now);
        process.DomainEvents.OfType<DunningRetryRequested>().Count().ShouldBe(3);
        process.DomainEvents.Last().ShouldBeOfType<DunningExhausted>();
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_AfterDowntime_ShouldRunOneStepPerCall))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_AfterDowntime_ShouldRunOneStepPerCall()
    {
        // O worker ficou fora do ar até 10/12: todos os passos estão atrasados.
        var process = NewProcess();
        var today = Date("2026-12-10");

        process.ExecuteNextStep(DunningPolicy.Default, today, Now);

        process.RetryAttempts.ShouldBe(1);
        process.IsDue(today).ShouldBeTrue();   // o próximo também já venceu: sai na próxima chamada
    }

    [Fact(DisplayName = nameof(ExecuteNextStep_BeforeActionDate_ShouldThrow))]
    [Trait("Domain", "Dunning")]
    public void ExecuteNextStep_BeforeActionDate_ShouldThrow()
    {
        var process = NewProcess();

        Should.Throw<DomainException>(() => process.ExecuteNextStep(DunningPolicy.Default, Date("2026-12-01"), Now));
    }

    [Fact(DisplayName = nameof(Resolve_WhenRunning_ShouldStopTheProcess))]
    [Trait("Domain", "Dunning")]
    public void Resolve_WhenRunning_ShouldStopTheProcess()
    {
        var process = NewProcess();

        process.Resolve(Now);

        process.Status.ShouldBe(DunningStatus.Recovered);
        process.IsDue(Date("2026-12-31")).ShouldBeFalse();
    }

    [Fact(DisplayName = nameof(Resolve_WhenExhausted_ShouldStayExhausted))]
    [Trait("Domain", "Dunning")]
    public void Resolve_WhenExhausted_ShouldStayExhausted()
    {
        var process = NewProcess();
        foreach (var day in new[] { "2026-12-02", "2026-12-04", "2026-12-06", "2026-12-08" })
            process.ExecuteNextStep(DunningPolicy.Default, Date(day), Now);

        process.Resolve(Now);

        process.Status.ShouldBe(DunningStatus.Exhausted);
    }

    private static DunningProcess NewProcess() =>
        DunningProcess.Start(
            TenantId.New(),
            InvoiceId.New(),
            new SubscriptionId(Guid.CreateVersion7()),
            DueDate,
            DunningPolicy.Default,
            Now);
}