using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.Payments.Domain.Common;
using Recorra.Payments.Domain.Mandates;
using Recorra.Payments.Domain.Mandates.Events;
using static Recorra.Payments.UnitTests.TestClock;

namespace Recorra.Payments.UnitTests.Mandates;

public class MandateTests
{
    [Fact(DisplayName = nameof(Create_ShouldStartPending_WithRecurrenceIdInPixFormat))]
    [Trait("Domain", "Mandate")]
    public void Create_ShouldStartPending_WithRecurrenceIdInPixFormat()
    {
        var mandate = NewMandate();

        mandate.Status.ShouldBe(MandateStatus.Pending);
        mandate.PspRecurrenceId.ShouldStartWith("RN");
        mandate.PspRecurrenceId.Length.ShouldBe(34);
    }

    [Theory(DisplayName = nameof(Create_WithInvalidDocument_ShouldThrow))]
    [Trait("Domain", "Mandate")]
    [InlineData("529.982.247-25")]   // com pontuação: a API normaliza antes
    [InlineData("1234")]
    [InlineData("")]
    public void Create_WithInvalidDocument_ShouldThrow(string document) =>
        Should.Throw<DomainException>(() => NewMandate(document));

    [Theory(DisplayName = nameof(Approve_FromPendingOrAwaiting_ShouldActivate))]
    [Trait("Domain", "Mandate")]
    [InlineData(false)]
    [InlineData(true)]
    public void Approve_FromPendingOrAwaiting_ShouldActivate(bool submittedFirst)
    {
        var mandate = NewMandate();
        if (submittedFirst)
            mandate.MarkSubmitted(Now);

        mandate.Approve(Now);
        mandate.Approve(Now);   // webhook duplicado

        mandate.Status.ShouldBe(MandateStatus.Active);
        mandate.DomainEvents.Single().ShouldBeOfType<MandateActivated>();
    }

    [Fact(DisplayName = nameof(Approve_AfterCanceled_ShouldBeIgnored))]
    [Trait("Domain", "Mandate")]
    public void Approve_AfterCanceled_ShouldBeIgnored()
    {
        // "Aprovada" atrasada depois de "cancelada pelo pagador": cancelado é final.
        var mandate = NewMandate();
        mandate.Approve(Now);
        mandate.Cancel("Cancelada pelo pagador", Now);
        mandate.ClearDomainEvents();

        mandate.Approve(Now);

        mandate.Status.ShouldBe(MandateStatus.Canceled);
        mandate.DomainEvents.ShouldBeEmpty();
    }

    [Theory(DisplayName = nameof(CanCharge_ShouldRequireActiveAndWithinLimit))]
    [Trait("Domain", "Mandate")]
    [InlineData(true, 149.90, true)]
    [InlineData(true, 200.00, true)]
    [InlineData(true, 200.01, false)]
    [InlineData(false, 10.00, false)]
    public void CanCharge_ShouldRequireActiveAndWithinLimit(bool active, double amount, bool expected)
    {
        var mandate = NewMandate();
        if (active)
            mandate.Approve(Now);

        mandate.CanCharge(Money.Of((decimal)amount)).ShouldBe(expected);
    }

    [Fact(DisplayName = nameof(Reject_ShouldBeFinal))]
    [Trait("Domain", "Mandate")]
    public void Reject_ShouldBeFinal()
    {
        var mandate = NewMandate();
        mandate.MarkSubmitted(Now);

        mandate.Reject("rejected_by_payer", Now);
        mandate.Approve(Now);

        mandate.Status.ShouldBe(MandateStatus.Rejected);
        mandate.DomainEvents.Single().ShouldBeOfType<MandateEnded>().Status.ShouldBe(MandateStatus.Rejected);
    }

    private static Mandate NewMandate(string document = "52998224725") =>
        Mandate.Create(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            "Joe Silva", document, Money.Of(200m), Now);
}