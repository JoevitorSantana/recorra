using Recorra.Billing.Domain.Dunning;

namespace Recorra.Billing.Application;

/// <summary>
/// Regras de negócio configuráveis do faturamento. Hoje, uma para a plataforma toda;
/// no futuro, uma por merchant (lida do Accounts).
/// </summary>
public sealed record BillingPolicies(int InvoiceLeadDays, DunningPolicy Dunning)
{
    public static BillingPolicies Default { get; } = new(InvoiceLeadDays: 5, Dunning: DunningPolicy.Default);
}