using Recorra.Billing.Domain.Common;
using Recorra.Billing.Domain.Invoices;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using static Recorra.Billing.UnitTests.TestClock;

namespace Recorra.Billing.UnitTests.Invoices;

internal sealed class InvoiceBuilder
{
    public const string FirstPayment = "E2E-0001";

    private InvoiceStatus _status = InvoiceStatus.Open;
    private DateOnly _anchor = Date("2026-12-01");

    public InvoiceBuilder InStatus(InvoiceStatus status)
    {
        _status = status;
        return this;
    }

    public InvoiceBuilder WithAnchor(DateOnly anchor)
    {
        _anchor = anchor;
        return this;
    }

    public Invoice Build()
    {
        var invoice = Invoice.Issue(
            TenantId.New(),
            new SubscriptionId(Guid.CreateVersion7()),
            new CustomerId(Guid.CreateVersion7()),
            BillingPeriod.For(_anchor, BillingCycle.Monthly, 0),
            Money.Of(149.90m),
            Now);

        // Leva ao estado pedido só com métodos de negócio (mesma técnica do SubscriptionBuilder).
        var dayAfterDue = invoice.DueDate.AddDays(1);
        switch (_status)
        {
            case InvoiceStatus.Open:
                break;
            case InvoiceStatus.Overdue:
                invoice.MarkOverdue(dayAfterDue, Now);
                break;
            case InvoiceStatus.Paid:
                invoice.MarkPaid(FirstPayment, Now);
                break;
            case InvoiceStatus.Void:
                invoice.Void("Anulada pelo builder de testes", Now);
                break;
            case InvoiceStatus.Uncollectible:
                invoice.MarkOverdue(dayAfterDue, Now);
                invoice.MarkUncollectible(Now);
                break;
            default:
                throw new InvalidOperationException($"Status não suportado pelo builder: {_status}.");
        }

        invoice.ClearDomainEvents();
        return invoice;
    }
}