using Recorra.Billing.Domain.Dunning;
using Recorra.Billing.Domain.Dunning.Events;
using Recorra.Billing.Domain.Invoices;
using Recorra.Billing.Domain.Invoices.Events;
using Recorra.BuildingBlocks.Application.IntegrationEvents;
using Recorra.BuildingBlocks.Domain.SeedWork;
using Recorra.Contracts;
using Recorra.Contracts.Billing;

namespace Recorra.Billing.Application.IntegrationEvents;

/// <summary>
/// Published Language do Billing. Chave = Id da ASSINATURA: todos os eventos de faturas
/// de uma assinatura caem na mesma partição, na ordem, e o Subscriptions os consome assim.
/// </summary>
public sealed class BillingIntegrationEventMapper : IIntegrationEventMapper
{
    public const string RefundReasonVoided = "invoice_voided";
    public const string RefundReasonDuplicate = "duplicate_payment";

    public IEnumerable<OutgoingIntegrationEvent> Map(IAggregateRoot aggregate, IDomainEvent domainEvent) =>
        (aggregate, domainEvent) switch
        {
            (Invoice i, InvoiceIssued e) => [Publish(i, new InvoiceIssuedV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.CustomerId.Value,
                i.PeriodIndex, i.PeriodStart, i.PeriodEnd, i.DueDate, i.Total.Amount, i.Total.Currency))],

            (Invoice i, InvoicePaid e) => [Publish(i, new InvoicePaidV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value,
                i.PeriodIndex, i.Total.Amount, i.Total.Currency))],

            (Invoice i, InvoiceOverdue e) => [Publish(i, new InvoiceOverdueV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.PeriodIndex))],

            (Invoice i, InvoiceVoided e) => [Publish(i, new InvoiceVoidedV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.PeriodIndex, e.Reason))],

            (Invoice i, InvoiceMarkedUncollectible e) => [Publish(i, new InvoiceUncollectibleV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value, i.PeriodIndex))],

            (Invoice i, PaymentReceivedForVoidedInvoice e) => [Publish(i, new InvoiceRefundRequiredV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value,
                e.PaymentReference, RefundReasonVoided))],

            (Invoice i, DuplicatePaymentReceived e) => [Publish(i, new InvoiceRefundRequiredV1(
                e.EventId, e.OccurredAt, i.TenantId.Value, i.Id.Value, i.SubscriptionId.Value,
                e.PaymentReference, RefundReasonDuplicate))],

            (DunningProcess d, DunningRetryRequested e) => [new OutgoingIntegrationEvent(
                BillingTopics.Invoice,
                d.SubscriptionId.ToString(),
                new InvoiceChargeRetryRequestedV1(
                    e.EventId, e.OccurredAt, d.TenantId.Value, d.InvoiceId.Value, d.SubscriptionId.Value, e.Attempt))],

            // DunningExhausted não sai: o fato público é a fatura incobrável, publicado pela Invoice.
            _ => [],
        };

    private static OutgoingIntegrationEvent Publish(Invoice invoice, IIntegrationEvent integrationEvent) =>
        new(BillingTopics.Invoice, invoice.SubscriptionId.ToString(), integrationEvent);
}