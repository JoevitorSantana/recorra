using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.Payments.Domain.Charges;
using Recorra.Payments.Domain.Charges.Events;
using static Recorra.Payments.UnitTests.TestClock;

namespace Recorra.Payments.UnitTests.Charges;

public class ChargeTests
{
    // ---------- Create ----------

    [Fact(DisplayName = nameof(Create_ShouldStartPending_WithTxidDerivedFromId))]
    [Trait("Domain", "Charge")]
    public void Create_ShouldStartPending_WithTxidDerivedFromId()
    {
        var charge = new ChargeBuilder().Build();

        charge.Status.ShouldBe(ChargeStatus.Pending);
        charge.Txid.ShouldBe(charge.Id.Value.ToString("N"));
        charge.Txid.Length.ShouldBe(32);   // a faixa do Pix é de 26 a 35
    }

    [Fact(DisplayName = nameof(Create_PixAutomaticWithoutRecurrence_ShouldThrow))]
    [Trait("Domain", "Charge")]
    public void Create_PixAutomaticWithoutRecurrence_ShouldThrow()
    {
        Should.Throw<DomainException>(() => Charge.Create(
            Recorra.BuildingBlocks.Domain.SharedKernel.TenantId.New(),
            new(Guid.CreateVersion7()), new(Guid.CreateVersion7()), new(Guid.CreateVersion7()),
            1, ChargeMethod.PixAutomatic, Recorra.BuildingBlocks.Domain.SharedKernel.Money.Of(10m),
            Date("2026-12-01"), pspRecurrenceId: null, Now));
    }

    // ---------- Submissão ----------

    [Fact(DisplayName = nameof(MarkSubmitted_ShouldAwaitPaymentAndPublish))]
    [Trait("Domain", "Charge")]
    public void MarkSubmitted_ShouldAwaitPaymentAndPublish()
    {
        var charge = new ChargeBuilder().Build();

        charge.MarkSubmitted("000201...", Now);

        charge.Status.ShouldBe(ChargeStatus.AwaitingPayment);
        charge.PixCopyPaste.ShouldBe("000201...");
        charge.DomainEvents.Single().ShouldBeOfType<ChargeAwaitingPayment>();
    }

    [Fact(DisplayName = nameof(RegisterPspFailure_Transient_ShouldStayPending))]
    [Trait("Domain", "Charge")]
    public void RegisterPspFailure_Transient_ShouldStayPending()
    {
        var charge = new ChargeBuilder().Build();

        charge.RegisterPspFailure("503", permanent: false, Now);

        charge.Status.ShouldBe(ChargeStatus.Pending);
        charge.PspAttempts.ShouldBe(1);
        charge.LastError.ShouldBe("503");
        charge.NextPspAttemptAt.ShouldBe(Now.AddSeconds(2));   // backoff: o job não insiste no mesmo segundo
    }

    [Fact(DisplayName = nameof(RegisterPspFailure_TooManyTransients_ShouldFail))]
    [Trait("Domain", "Charge")]
    public void RegisterPspFailure_TooManyTransients_ShouldFail()
    {
        var charge = new ChargeBuilder().Build();

        for (var i = 0; i < Charge.MaxPspAttempts; i++)
            charge.RegisterPspFailure("503", permanent: false, Now);

        charge.Status.ShouldBe(ChargeStatus.Failed);
        charge.DomainEvents.Single().ShouldBeOfType<ChargeFailed>();
    }

    [Fact(DisplayName = nameof(RegisterPspFailure_Permanent_ShouldFailImmediately))]
    [Trait("Domain", "Charge")]
    public void RegisterPspFailure_Permanent_ShouldFailImmediately()
    {
        var charge = new ChargeBuilder().Build();

        charge.RegisterPspFailure("409 txid em conflito", permanent: true, Now);

        charge.Status.ShouldBe(ChargeStatus.Failed);
    }

    // ---------- Settle ----------

    [Theory(DisplayName = nameof(Settle_FromAnyUnsettledStatus_ShouldSettle))]
    [Trait("Domain", "Charge")]
    [InlineData(ChargeStatus.Pending)]
    [InlineData(ChargeStatus.AwaitingPayment)]
    [InlineData(ChargeStatus.CancellationRequested)]
    [InlineData(ChargeStatus.Canceled)]
    [InlineData(ChargeStatus.Failed)]
    [InlineData(ChargeStatus.Expired)]
    public void Settle_FromAnyUnsettledStatus_ShouldSettle(ChargeStatus status)
    {
        // Dinheiro recebido nunca é ignorado.
        var charge = new ChargeBuilder().InStatus(status).Build();

        charge.Settle("E2E-1", Now, Now);

        charge.Status.ShouldBe(ChargeStatus.Settled);
        charge.PaymentReference.ShouldBe("E2E-1");
        var settled = charge.DomainEvents.Single().ShouldBeOfType<ChargeSettled>();
        settled.PreviousStatus.ShouldBe(status);
    }

    [Fact(DisplayName = nameof(Settle_SameReferenceTwice_ShouldBeIdempotent))]
    [Trait("Domain", "Charge")]
    public void Settle_SameReferenceTwice_ShouldBeIdempotent()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.Settled).Build();

        charge.Settle(ChargeBuilder.FirstPayment, Now, Now);

        charge.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(Settle_DifferentReferenceWhenSettled_ShouldThrow))]
    [Trait("Domain", "Charge")]
    public void Settle_DifferentReferenceWhenSettled_ShouldThrow()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.Settled).Build();

        Should.Throw<DomainException>(() => charge.Settle("E2E-OUTRO", Now, Now));
    }

    // ---------- Fora de ordem ----------

    [Theory(DisplayName = nameof(FailOrExpire_AfterSettled_ShouldBeIgnored))]
    [Trait("Domain", "Charge")]
    [InlineData(true)]
    [InlineData(false)]
    public void FailOrExpire_AfterSettled_ShouldBeIgnored(bool fail)
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.Settled).Build();

        if (fail)
            charge.Fail("SALDO_INSUFICIENTE", Now);
        else
            charge.Expire(Now);

        charge.Status.ShouldBe(ChargeStatus.Settled);
        charge.DomainEvents.ShouldBeEmpty();
    }

    // ---------- Cancelamento ----------

    [Fact(DisplayName = nameof(RequestCancellation_WhenPending_ShouldCancelLocally))]
    [Trait("Domain", "Charge")]
    public void RequestCancellation_WhenPending_ShouldCancelLocally()
    {
        // Ainda não foi ao PSP: não há o que cancelar lá.
        var charge = new ChargeBuilder().Build();

        charge.RequestCancellation(Now);

        charge.Status.ShouldBe(ChargeStatus.Canceled);
    }

    [Fact(DisplayName = nameof(RequestCancellation_WhenAwaitingPayment_ShouldAskThePsp))]
    [Trait("Domain", "Charge")]
    public void RequestCancellation_WhenAwaitingPayment_ShouldAskThePsp()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.AwaitingPayment).Build();

        charge.RequestCancellation(Now);

        charge.Status.ShouldBe(ChargeStatus.CancellationRequested);
    }

    [Fact(DisplayName = nameof(RequestCancellation_WhenSettled_ShouldBeNoOp))]
    [Trait("Domain", "Charge")]
    public void RequestCancellation_WhenSettled_ShouldBeNoOp()
    {
        // A corrida pagamento × cancelamento: o pagamento chegou primeiro. Quem corrige é o estorno.
        var charge = new ChargeBuilder().InStatus(ChargeStatus.Settled).Build();

        charge.RequestCancellation(Now);

        charge.Status.ShouldBe(ChargeStatus.Settled);
    }

    [Fact(DisplayName = nameof(RejectCancellation_ShouldGoBackToAwaitingPayment))]
    [Trait("Domain", "Charge")]
    public void RejectCancellation_ShouldGoBackToAwaitingPayment()
    {
        // O PSP respondeu "já foi paga": o webhook do pagamento está a caminho.
        var charge = new ChargeBuilder().InStatus(ChargeStatus.CancellationRequested).Build();

        charge.RejectCancellation(Now);

        charge.Status.ShouldBe(ChargeStatus.AwaitingPayment);
    }

    // ---------- Estorno ----------

    [Fact(DisplayName = nameof(RequestRefund_WhenSettled_ShouldRequest))]
    [Trait("Domain", "Charge")]
    public void RequestRefund_WhenSettled_ShouldRequest()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.Settled).Build();

        charge.RequestRefund(ChargeBuilder.FirstPayment, "invoice_voided", Now);

        charge.Status.ShouldBe(ChargeStatus.RefundRequested);
        charge.RefundId.ShouldNotBeNull();
        charge.RefundReason.ShouldBe("invoice_voided");
    }

    [Fact(DisplayName = nameof(RequestRefund_Twice_ShouldBeIdempotent))]
    [Trait("Domain", "Charge")]
    public void RequestRefund_Twice_ShouldBeIdempotent()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.RefundRequested).Build();
        var refundId = charge.RefundId;

        charge.RequestRefund(ChargeBuilder.FirstPayment, "duplicate_payment", Now);

        charge.Status.ShouldBe(ChargeStatus.RefundRequested);
        charge.RefundId.ShouldBe(refundId);
    }

    [Fact(DisplayName = nameof(RequestRefund_WithAnotherReference_ShouldThrow))]
    [Trait("Domain", "Charge")]
    public void RequestRefund_WithAnotherReference_ShouldThrow()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.Settled).Build();

        Should.Throw<DomainException>(() => charge.RequestRefund("E2E-OUTRO", "duplicate_payment", Now));
    }

    [Fact(DisplayName = nameof(RequestRefund_WhenNotSettled_ShouldThrow))]
    [Trait("Domain", "Charge")]
    public void RequestRefund_WhenNotSettled_ShouldThrow()
    {
        var charge = new ChargeBuilder().InStatus(ChargeStatus.AwaitingPayment).Build();

        Should.Throw<DomainException>(() => charge.RequestRefund("E2E-1", "duplicate_payment", Now));
    }

    [Fact(DisplayName = nameof(CompleteRefund_BeforeSubmissionWasRecorded_ShouldStillComplete))]
    [Trait("Domain", "Charge")]
    public void CompleteRefund_BeforeSubmissionWasRecorded_ShouldStillComplete()
    {
        // O webhook da devolução chegou antes de gravarmos a resposta do pedido.
        var charge = new ChargeBuilder().InStatus(ChargeStatus.RefundRequested).Build();

        charge.CompleteRefund(Now);
        charge.CompleteRefund(Now);   // duplicado

        charge.Status.ShouldBe(ChargeStatus.Refunded);
        charge.DomainEvents.Single().ShouldBeOfType<ChargeRefunded>();
    }
}