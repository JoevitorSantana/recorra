using Recorra.Billing.Domain.Common;

namespace Recorra.Billing.Domain.Invoices;

/// <summary>A chave natural de uma fatura: um período de uma assinatura.</summary>
public readonly record struct IssuedPeriod(SubscriptionId SubscriptionId, int PeriodIndex);