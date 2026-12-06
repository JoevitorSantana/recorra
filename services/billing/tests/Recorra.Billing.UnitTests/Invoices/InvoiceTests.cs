using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Invoices.Events;
using Recorra.BuildingBlocks.Domain.Exceptions;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Invoices;

public class InvoiceTests
{
    // ---------- Issue ----------

    [Fact(DisplayName = nameof(Issue_ShouldCreateOpenInvoiceDueAtPeriodStart))]
    [Trait("Domain", "Invoice")]
    public void Issue_ShouldCreateOpenInvoiceDueAtPeriodStart()
    {
        var period = BillingPeriod.For(Date("2026-12-01"), BillingCycle.Monthly, 2);

        var invoice = Invoice.Issue(
            TenantId.New(), new SubscriptionId(Guid.CreateVersion7()), new CustomerId(Guid.CreateVersion7()),
            period, Money.Of(149.90m), Now);

        invoice.Status.ShouldBe(InvoiceStatus.Open);
        invoice.PeriodIndex.ShouldBe(2);
        invoice.PeriodStart.ShouldBe(Date("2027-02-01"));
        invoice.PeriodEnd.ShouldBe(Date("2027-02-28"));
        invoice.DueDate.ShouldBe(Date("2027-02-01"));
        invoice.Total.ShouldBe(Money.Of(149.90m));
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceIssued>().PeriodIndex.ShouldBe(2);
    }

    // ---------- MarkPaid ----------

    [Theory(DisplayName = nameof(MarkPaid_FromPayableStatus_ShouldPay))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Open)]
    [InlineData(InvoiceStatus.Overdue)]
    [InlineData(InvoiceStatus.Uncollectible)]
    public void MarkPaid_FromPayableStatus_ShouldPay(InvoiceStatus status)
    {
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        invoice.MarkPaid("E2E-0002", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.PaymentReference.ShouldBe("E2E-0002");
        invoice.PaidAt.ShouldBe(Now);
        invoice.DomainEvents.Single().ShouldBeOfType<InvoicePaid>();
    }

    [Fact(DisplayName = nameof(MarkPaid_SameReferenceTwice_ShouldBeIdempotent))]
    [Trait("Domain", "Invoice")]
    public void MarkPaid_SameReferenceTwice_ShouldBeIdempotent()
    {
        // O webhook duplicado do banco.
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Paid).Build();

        invoice.MarkPaid(InvoiceBuilder.FirstPayment, Now);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.DomainEvents.ShouldBeEmpty();
    }

    [Fact(DisplayName = nameof(MarkPaid_DifferentReferenceWhenPaid_ShouldFlagDuplicatePayment))]
    [Trait("Domain", "Invoice")]
    public void MarkPaid_DifferentReferenceWhenPaid_ShouldFlagDuplicatePayment()
    {
        // O cliente pagou duas vezes: o segundo dinheiro precisa voltar.
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Paid).Build();

        invoice.MarkPaid("E2E-0002", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Paid);
        invoice.PaymentReference.ShouldBe(InvoiceBuilder.FirstPayment);
        invoice.DomainEvents.Single().ShouldBeOfType<DuplicatePaymentReceived>().PaymentReference.ShouldBe("E2E-0002");
    }

    [Fact(DisplayName = nameof(MarkPaid_WhenVoid_ShouldStayVoidAndFlagRefund))]
    [Trait("Domain", "Invoice")]
    public void MarkPaid_WhenVoid_ShouldStayVoidAndFlagRefund()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Void).Build();

        invoice.MarkPaid("E2E-0002", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Void);
        invoice.DomainEvents.Single().ShouldBeOfType<PaymentReceivedForVoidedInvoice>();
    }

    [Theory(DisplayName = nameof(MarkPaid_WithoutReference_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    [InlineData("")]
    [InlineData("   ")]
    public void MarkPaid_WithoutReference_ShouldThrow(string reference)
    {
        var invoice = new InvoiceBuilder().Build();

        Should.Throw<DomainException>(() => invoice.MarkPaid(reference, Now));
        invoice.Status.ShouldBe(InvoiceStatus.Open);
    }

    // ---------- MarkOverdue ----------

    [Fact(DisplayName = nameof(MarkOverdue_AfterDueDate_ShouldMoveToOverdue))]
    [Trait("Domain", "Invoice")]
    public void MarkOverdue_AfterDueDate_ShouldMoveToOverdue()
    {
        var invoice = new InvoiceBuilder().Build();

        invoice.MarkOverdue(invoice.DueDate.AddDays(1), Now);

        invoice.Status.ShouldBe(InvoiceStatus.Overdue);
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceOverdue>();
    }

    [Fact(DisplayName = nameof(MarkOverdue_OnDueDate_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    public void MarkOverdue_OnDueDate_ShouldThrow()
    {
        // No dia do vencimento o cliente ainda pode pagar: só vence no dia seguinte.
        var invoice = new InvoiceBuilder().Build();

        Should.Throw<DomainException>(() => invoice.MarkOverdue(invoice.DueDate, Now));
    }

    [Theory(DisplayName = nameof(MarkOverdue_WhenNotOpen_ShouldBeNoOp))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Overdue)]
    [InlineData(InvoiceStatus.Paid)]
    [InlineData(InvoiceStatus.Void)]
    [InlineData(InvoiceStatus.Uncollectible)]
    public void MarkOverdue_WhenNotOpen_ShouldBeNoOp(InvoiceStatus status)
    {
        // Corrida pagamento × vencimento: se o pagamento chegou primeiro, não há o que vencer.
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        invoice.MarkOverdue(invoice.DueDate.AddDays(10), Now);

        invoice.Status.ShouldBe(status);
        invoice.DomainEvents.ShouldBeEmpty();
    }

    // ---------- Void ----------

    [Theory(DisplayName = nameof(Void_FromOpenOrOverdue_ShouldVoid))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Open)]
    [InlineData(InvoiceStatus.Overdue)]
    public void Void_FromOpenOrOverdue_ShouldVoid(InvoiceStatus status)
    {
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        invoice.Void("Assinatura cancelada", Now);

        invoice.Status.ShouldBe(InvoiceStatus.Void);
        invoice.VoidReason.ShouldBe("Assinatura cancelada");
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceVoided>();
    }

    [Theory(DisplayName = nameof(Void_WhenPaidOrUncollectible_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    [InlineData(InvoiceStatus.Paid)]
    [InlineData(InvoiceStatus.Uncollectible)]
    public void Void_WhenPaidOrUncollectible_ShouldThrow(InvoiceStatus status)
    {
        var invoice = new InvoiceBuilder().InStatus(status).Build();

        Should.Throw<InvalidInvoiceTransitionException>(() => invoice.Void("Teste", Now));
        invoice.Status.ShouldBe(status);
    }

    [Fact(DisplayName = nameof(Void_Twice_ShouldBeIdempotent))]
    [Trait("Domain", "Invoice")]
    public void Void_Twice_ShouldBeIdempotent()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Void).Build();

        invoice.Void("De novo", Now);

        invoice.DomainEvents.ShouldBeEmpty();
    }

    // ---------- MarkUncollectible ----------

    [Fact(DisplayName = nameof(MarkUncollectible_FromOverdue_ShouldGiveUp))]
    [Trait("Domain", "Invoice")]
    public void MarkUncollectible_FromOverdue_ShouldGiveUp()
    {
        var invoice = new InvoiceBuilder().InStatus(InvoiceStatus.Overdue).Build();

        invoice.MarkUncollectible(Now);

        invoice.Status.ShouldBe(InvoiceStatus.Uncollectible);
        invoice.DomainEvents.Single().ShouldBeOfType<InvoiceMarkedUncollectible>();
    }

    [Fact(DisplayName = nameof(MarkUncollectible_FromOpen_ShouldThrow))]
    [Trait("Domain", "Invoice")]
    public void MarkUncollectible_FromOpen_ShouldThrow()
    {
        var invoice = new InvoiceBuilder().Build();

        Should.Throw<InvalidInvoiceTransitionException>(() => invoice.MarkUncollectible(Now));
    }
}